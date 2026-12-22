using System.Numerics;
using NavAdapter;

internal static class MovementTests
{
    public static void Run(Action<bool,string> check)
    {
        var nav = new FakeMoves();
        int native = 0, stops = 0, failures = 0;
        long now = 0;
        var mount = new FakeMount();
        var m = new SimpleMove(nav, _ => failures++, mount, () => now, () => now);
        const string owner = "DalamudMCP";
        bool Start(bool prefer = true, bool fly = false, float range = 0, bool busy = false, MoveOptions options = default) =>
            m.Start(owner, prefer, Vector3.One, fly, range, () => busy, () => { native++; return true; }, options);
        void Stop(string caller = owner) => m.Stop(caller, () => stops++);
        bool Finding() => m.Observe(true, () => false);
        bool Running() => m.Observe(false, () => false);

        check(Start(false) && native == 1 && nav.Current == 0, "native route");
        check(m.LastAccepted == "DalamudMCP  →  vnavmesh", "record the actual native destination");
        check(!Start(busy:true) && nav.Current == 0, "native busy");
        nav.Current = 900;
        check(!Start() && nav.Current == 900, "existing external Navex move untouched");
        nav.Current = 0;
        nav.Available = false;
        check(Start() && native == 2, "not ready falls back");
        check(m.LastFallback == "地図の準備中", "movement fallback diagnostics");
        nav.Available = true;
        nav.Reject = true;
        check(Start() && native == 3 && m.Fallbacks == 2, "zero plan ID falls back");
        nav.Reject = false;
        nav.Throw = true;
        check(!Start() && failures == 1 && native == 3, "ambiguous submission never double starts");
        nav.Throw = false;
        check(Start() && nav.Last == (Vector3.One,Travel.Ground,0f) && m.Accepted == 1, "MoveTo");
        check(m.LastAccepted == m.CurrentMove && m.LastAccepted!.Contains("Navex"), "record the actual Navex destination");
        check(Finding() && !Running(), "planning");
        check(m.Activity == "経路を計算中" && m.CurrentMove!.Contains(owner), "active movement diagnostics");
        Console.WriteLine($"GetInfo reads for one status pair: {nav.Reads}");
        check(nav.Reads == 1, "one GetInfo for both status requests");
        now++;
        nav.Phase = 2;
        check(Finding() && !Running(), "ready is not idle");
        now++;
        nav.Phase = 3;
        check(!Finding() && Running(), "running");
        now++;
        nav.Phase = 4;
        check(!Finding() && Running(), "paused");
        check(m.Activity == "一時停止中", "paused movement diagnostics");
        check(nav.Reads == 4 && m.InfoReuses == 4, "refresh on each new frame");
        nav.Current = 900;
        check(!Running(), "same-frame replacement invalidates ownership");
        nav.Current = 1;
        check(!Start(false) && native == 3 && m.RetainHandlers, "switch preference while moving");
        Stop("AnotherPlugin");
        check(Running() && nav.Released.Count == 0 && stops == 0, "foreign stop ignored");
        Stop();
        Stop();
        check(!Running() && !Finding() && nav.Released.SequenceEqual([1UL]) && stops == 0,
            "MCP CancelAll followed by Stop");
        check(m.Activity == "待機中" && m.CurrentMove == null, "cleared movement diagnostics");
        Stop("AnotherPlugin");
        check(stops == 1, "unrelated native stop passes through after owner cancels");
        Stop();
        check(stops == 1, "owner duplicate stop still suppressed");
        m.Tick();
        Stop();
        check(stops == 2 && !m.RetainHandlers, "native stop restored");
        check(Start(fly:true, range:3.25f) && nav.Last == (Vector3.One,Travel.Flight,3.25f), "MoveCloseTo flight and tolerance");
        check(Finding() && nav.Reads == 5, "new ticket in same frame needs fresh info");
        Stop();
        check(nav.Current == 0 && nav.Released.Last() == 2, "stop while planning");
        Start();
        nav.Current = 900;
        m.Tick();
        check(nav.Current == 900 && nav.Released.Last() == 3, "replacement move survives");
        nav.Current = 0;
        Start();
        nav.Epoch++;
        m.Tick();
        check(nav.Released.Count == 3 && nav.Current == 4, "session changed, never release recycled ID");
        nav.Current = 0;
        Start();
        nav.Current = 0;
        m.Tick();
        check(nav.Released.Last() == 5, "natural completion");
        Start();
        m.Reset(false);
        check(nav.Current == 6 && !m.RetainHandlers, "Navex reload discards stale plan");
        nav.Current = 0;
        Start();
        m.Reset(true);
        check(nav.Current == 0 && nav.Released.Last() == 7, "adapter unload releases its move");

        check(MoveOptions.TryParse(["hybrid", "mount"], out var hybrid) &&
              hybrid.Resolve(false) == Travel.Hybrid && hybrid.Resolve(true) == Travel.Hybrid && hybrid.Mount,
              "hybrid ignores the legacy flight flag");
        check(MoveOptions.TryParse(["auto"], out var auto) && !auto.Mount &&
              auto.Resolve(true) == Travel.Flight && auto.Resolve(false) == Travel.Ground, "auto compatibility");
        check(!MoveOptions.TryParse(["ground", "mount"], out _) &&
              !MoveOptions.TryParse(["0"], out _) && !MoveOptions.TryParse(["flight", "bad"], out _),
              "invalid options rejected");
        check(Start(fly:true, options:new(Travel.Ground,false)) && nav.Last.Item2 == Travel.Ground,
              "ground override");
        Stop();
        check(Start(options:new(Travel.Flight,false)) && nav.Last.Item2 == Travel.Flight,
              "flight override");
        nav.Phase = 3;
        nav.NeedsFlight = true;
        m.Tick();
        check(mount.Calls == 0, "mount is opt-in");
        Stop();
        check(Start(range:2.5f, options:hybrid) && nav.Checked == Travel.Hybrid &&
              nav.Last == (Vector3.One, Travel.Hybrid, 2.5f), "hybrid preserves tolerance");
        void Advance(int ms = 250) { now += ms; m.Tick(); }
        Advance();
        nav.Phase = 4;
        Advance();
        nav.Phase = 3;
        nav.NeedsFlight = false;
        Advance();
        check(mount.Calls == 0, "no mount when planning, paused, walking or diving");
        nav.NeedsFlight = true;
        mount.Mounted = true;
        Advance();
        check(mount.Calls == 0, "already mounted");
        mount.Mounted = false;
        Advance();
        Advance(3750);
        check(mount.Calls == 1, "summon once per cooldown");
        Advance();
        Advance(4000);
        Advance(4000);
        check(mount.Calls == 3, "bounded summons");
        Advance(3000);
        check(nav.Current == 0 && failures == 2, "timeout stops owned move");
        Start(options:hybrid);
        nav.Phase = 3;
        nav.Current = 1234;
        Advance();
        check(mount.Calls == 3 && nav.Current == 1234, "never mount for replacement");
        nav.Current = 0;
        Start(options:hybrid);
        nav.Phase = 3;
        Stop();
        Advance();
        check(mount.Calls == 3 && nav.Current == 0, "stop prevents delayed summon");
        Start(options:hybrid);
        nav.Phase = 3;
        mount.Allowed = false;
        Advance();
        Advance(500);
        check(mount.Calls == 4, "throttle unavailable mount");
        mount.Mounted = true;
        Advance(16000);
        check(nav.Current != 0, "mount success clears timeout");
        nav.FailRead = true;
        check(Finding(), "failed read does not report arrival");
        nav.FailRead = false;
        check(Running(), "retry failed GetInfo within frame");
        int reads = nav.Reads;
        now += 250;
        mount.Mounted = false;
        m.Tick();
        check(Running() && nav.Reads == reads + 1, "mount and status share one read");
        Stop();

        bool Single(Vector3 p, float range = 0) => m.Start(owner, true, p, false, range, () => false, null);
        int previousFallbacks = m.Fallbacks;
        nav.Available = false;
        check(!Single(Vector3.One) && m.Rejections == 1 && m.Fallbacks == previousFallbacks,
            "standalone unready movement cannot fall back");
        nav.Available = true;
        check(!Single(new(float.NaN)) && !Single(Vector3.One, -1) && nav.Current == 0,
            "reject bad standalone destination or range");
        check(Single(Vector3.One) && Finding(), "standalone movement");
        nav.Phase = 3;
        now++;
        var remaining = m.Waypoints();
        remaining.Clear();
        check(m.WaypointCount() == 2 && m.Waypoints().Count == 2 && Running(),
            "waypoint list is a copy of a shared per-frame snapshot");
        m.SetMovementAllowed("foreign", false);
        check(m.MovementAllowed && nav.Phase == 3, "cannot pause other owners");
        m.SetMovementAllowed(owner, false);
        check(!m.MovementAllowed && nav.Phase == 4 && Running(), "pause without losing ownership");
        m.SetMovementAllowed(owner, true);
        check(m.MovementAllowed && nav.Phase == 3, "resume owned path");
        Stop();
        m.Tolerance = .4f;
        var input = new List<Vector3> { Vector3.One, Vector3.UnitX, Vector3.UnitZ };
        m.Follow(owner, input, false);
        input.Clear();
        check(Running() && !Finding() && m.WaypointCount() == 3 && nav.Last == (Vector3.One, Travel.Ground, .4f),
            "Path.MoveTo snapshots caller waypoints and starts first target");
        nav.Phase = 5;
        nav.Current = 0;
        check(Running() && m.WaypointCount() == 2 && m.Waypoints().First() == Vector3.UnitX,
            "between legs report remaining points before the next update");
        m.Tick();
        check(m.Waypoints().SequenceEqual([Vector3.UnitX, Vector3.UnitZ])
            && nav.Last.Item1 == Vector3.UnitX && Running(), "advance on confirmed arrival only");
        nav.Phase = 7;
        nav.Current = 0;
        check(!Running() && m.WaypointCount() == 0, "cancellation is visible before the next update");
        m.Tick();
        check(nav.Current == 0 && !Running() && m.WaypointCount() == 0, "user input cancels remaining legs");
        m.Follow(owner, [Vector3.One, Vector3.UnitX], true);
        nav.Current = 999;
        nav.Phase = 5;
        m.Tick();
        check(nav.Current == 999 && nav.Last.Item1 == Vector3.One && !Running(), "replacement cancels remaining legs");
        nav.Current = 0;
        m.Follow(owner, [Vector3.One, Vector3.UnitX], true);
        nav.Epoch++;
        nav.Current = 0;
        nav.Phase = 5;
        m.Tick();
        check(nav.Current == 0 && !Running(), "new session cancels remaining legs");
        m.Follow(owner, [Vector3.One, Vector3.UnitX], true);
        Stop();
        m.Tick();
        check(nav.Current == 0 && !Running(), "stop cancels remaining legs");
    }

    private sealed class FakeMount : IMount
    {
        public bool Mounted { get; set; }
        public int Calls;
        public bool Allowed = true;
        public bool TrySummon() { Calls++; return Allowed; }

    }

    private sealed class FakeMoves : IMoves
    {
        public long Epoch { get; set; } = 1;
        public ulong Current { get; set; }
        public bool Available = true, Reject, Throw;
        public int Phase;
        public List<ulong> Released = [];
        public (Vector3, Travel, float) Last;
        private ulong next;
        public Travel Checked;
        public bool NeedsFlight;
        public bool Ready(Travel mode)
        {
            Checked = mode;
            return Available;
        }
        public int Reads;
        public bool FailRead;
        public void Pause(bool paused) => Phase = paused ? 4 : 3;
        public MoveStep Step(ulong id)
        {
            Reads++;
            if (FailRead) throw new InvalidOperationException();
            return new(Phase, NeedsFlight, null, [Vector3.UnitX, Vector3.UnitZ]);
        }
        public ulong Start(Vector3 destination, Travel mode, float tolerance)
        {
            if (Throw) throw new InvalidOperationException();
            if (Reject) return 0;
            Last = (destination, mode, tolerance);
            Phase = 1;
            return Current = ++next;
        }
        public void Release(ulong id)
        {
            Released.Add(id);
            if (Current == id) Current = 0;
        }
    }
}
