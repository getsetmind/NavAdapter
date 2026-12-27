using System.Numerics;
using NavAdapter;

internal static class RoutingTests
{
    public static void Run(Action<bool, string> check)
    {
        var policy = new Routing
        {
            PreferNavex = true,
            Standalone = true,
            Language = "zh",
            Overrides = new() { ["one"] = false, ["two"] = true },
            Movement = new() { ["two"] = "hybrid mount" }
        };
        check(policy.Migrate() && !policy.Migrate() && policy.Version == 2 && policy.Standalone && policy.Language == "zh", "keep standalone and language preferences from 0.4");
        check(policy.Select(null) == Engine.Navex && policy.Select("ONE") == Engine.Vnavmesh &&
            policy.Options("TWO") == new MoveOptions(Travel.Hybrid, true), "legacy overrides and options");
        check(policy.Configure(["mtr"]) && policy.Select("unknown") == Engine.Mtr &&
            policy.Select("one") == Engine.Vnavmesh && policy.Select("two") == Engine.Navex, "three engines");
        check(!policy.Configure(["set", "two", "mtr", "flight"]) &&
            policy.Select("two") == Engine.Navex, "reject unsupported mode without mutation");
        check(policy.Configure(["set", "two", "mtr"]) && policy.Options("two") == default &&
            policy.Select("two") == Engine.Mtr, "clear old mount policy on MTR switch");
        check(policy.Configure(["set", "two", "navex", "hybrid", "mount"]) &&
            policy.Options("TWO").Mount, "Navex per-caller options");
        check(policy.Configure(["set", "two", "default"]) && policy.Select("two") == Engine.Mtr &&
            !policy.Options("two").Mount, "restore default");
        check(policy.Configure(["off"]) && !policy.Needed(true) && policy.Routes.Count == 0, "off disables bridge shim");
        check(policy.Configure(["vnavmesh"]) && !policy.Needed(false) && policy.Needed(true),
            "supply missing cancel when only MTR hosts the channels");
        var all = new Backends(true, true, true, true, true);
        var pair = new Backends(false, true, true);
        check(Enum.GetValues<Engine>().All(e => all.Resolve(e) == e), "five available backends");
        check(pair.Resolve(Engine.Vnavmesh) == Engine.Mtr && pair.Resolve(Engine.Navex) == Engine.Navex,
            "vnavmesh disabled uses MTR by default");
        check(new Backends(true, false, false).Resolve(Engine.Mtr) == Engine.Vnavmesh &&
            new Backends(false, true, false).Resolve(Engine.Navex) == Engine.Mtr, "missing engine uses live host");

        check(policy.Configure(["set", "Caller", "nr"]) && policy.Select("caller") == Engine.NavReborn &&
            policy.Configure(["ariadne"]) && policy.Select(null) == Engine.Ariadne, "engine commands and aliases");
        check(new[] { "MappingTheRealm", "Ariadne", "NavReborn" }.All(n => !CallerUsage.IsCaller(n)),
            "exclude new engines from caller list");
        check(Localization.Engines.Select(label => Routing.Parse(label.ToLowerInvariant())).SequenceEqual(
            Enum.GetValues<Engine>().Cast<Engine?>()), "settings indices match command engines");
        var channel = new TestChannel();
        int cancels = 0;
        var slot = new Slot<Action>(new Provider(channel), a => channel.Action = a, _ => () => cancels++,
            _ => false, () => channel.Action = null, () => { });
        slot.Refresh();
        channel.Action!();
        check(slot.Active && cancels == 1, "synthesize missing Action");
        slot.Dispose();
        check(channel.Action == null, "remove synthesized Action");
        channel.Func = () => true;
        slot.Refresh();
        check(!slot.Active, "do not take an occupied channel");
        channel.Func = null;
        slot.Refresh();
        Action newer = () => cancels += 10;
        channel.Action = newer;
        slot.Dispose();
        check(channel.Action == newer, "do not remove newer provider");
        var old = new Slot<Action>(new Provider(channel), a => channel.Action = a, _ => () => { },
            _ => true, () => channel.Action = null);
        old.Refresh();
        old.Detach(false);
        check(channel.Action == null, "do not restore an unloaded MTR bridge");

        var mtr = new FakeMtr();
        int warnings = 0, fallback = 0;
        var queries = new MtrQueries(mtr, _ => warnings++);
        var request = new Request(Vector3.Zero, Vector3.One, true, 0);
        Task<List<Vector3>> Original() { fallback++; return Task.FromResult<List<Vector3>>([new(7)]); }
        var path = queries.Start(request, default, Original);
        queries.Tick();
        check(!path.IsCompleted && mtr.Request == request, "MTR pending and fly flag preserved");
        mtr.Path.SetResult([Vector3.One]);
        queries.Tick();
        check(path.Result.Single() == Vector3.One && queries.Successes == 1, "MTR vector array to list");
        mtr.Path = new();
        path = queries.Start(request with { Range = 1 }, default, Original);
        mtr.Path.SetResult([new(50)]);
        queries.Tick();
        check(path.Result.Single() == new Vector3(7) && fallback == 1, "preserve native tolerance on out-of-range path");
        using var cts = new CancellationTokenSource();
        mtr.Path = new();
        path = queries.Start(request, cts.Token, Original);
        cts.Cancel();
        queries.Tick();
        check(path.IsCanceled && mtr.Token.IsCancellationRequested && fallback == 1, "cancel without fallback");
        path = queries.Start(request, default, Original);
        queries.Reset();
        check(path.IsCanceled && mtr.Token.IsCancellationRequested && queries.Count == 0, "cancel on unload");
        mtr.Path = new();
        path = queries.Start(request, default, Original);
        mtr.Path.SetException(new InvalidOperationException());
        queries.Tick();
        check(path.IsFaulted && path.Exception!.InnerException is InvalidOperationException && fallback == 1,
            "MTR query failure is not retried after possible zone change");
        mtr.ReadyNow = false;
        check(queries.Start(request, default, Original).Result.Single() == new Vector3(7), "MTR mesh unavailable");

        bool finding = false, running = false;
        var nav = new FakeNav();
        var simple = new SimpleMove(nav, _ => warnings++, null!, () => 0, () => 0);
        int native = 0, stops = 0, bridgeStops = 0;
        var router = new MovementRouter(simple, mtr, () => nav.Current != 0, () => finding, () => running,
            () => { bridgeStops++; finding = running = false; }, _ => warnings++);
        bool Start(Backends hosts, Engine selected, string caller = "client") =>
            router.Start(hosts, selected, caller, Vector3.One, true, 2.5f, default, () => { native++; return true; });
        void Stop(string owner = "client") => router.Stop(owner, () => stops++);
        void Tick() { simple.Tick(); router.Tick(); }
        check(Start(all, Engine.Mtr) && native == 1 && router.MtrFallbacks == 1, "MTR unavailable before dispatch");
        mtr.ReadyNow = true;
        mtr.Busy = true;
        check(!Start(all, Engine.Navex) && !Start(all, Engine.Vnavmesh), "external MTR travel blocks other executors");
        mtr.Busy = false;
        nav.Current = 41;
        check(!Start(all, Engine.Mtr) && mtr.Starts == 0, "external Navex move blocks MTR");
        nav.Current = 0;
        check(Start(all, Engine.Mtr) && mtr.Last == (Vector3.One, true, 2.5f) && native == 1, "direct MTR close-to");
        check(router.Observe(true) && !router.Observe(false), "MTR awaiting start is not idle");
        mtr.Moving = true;
        check(!router.Observe(true) && router.Observe(false), "MTR moving");
        check(!Start(all, Engine.Navex) && !Start(all, Engine.Vnavmesh), "cannot switch mid-move");
        Stop("foreign");
        check(mtr.Stops == 0 && stops == 0, "foreign MTR stop ignored");
        Stop("CLIENT"); Stop();
        check(mtr.Stops == 1 && stops == 0 && router.RetainHandlers, "coalesce cancel and stop, keep handlers until complete");
        mtr.Moving = false;
        Tick();
        check(router.Observe(true), "MTR cancellation draining");
        mtr.Route.SetCanceled();
        Tick();
        check(!router.RetainHandlers && !router.Observe(true) && !router.Observe(false), "MTR cancel confirmed");
        mtr.Route = new();
        Start(all, Engine.Mtr);
        mtr.Route.SetException(new InvalidOperationException());
        Tick();
        check(!router.RetainHandlers && native == 1, "late failure never starts vnavmesh");
        mtr.Route = new();
        mtr.Route.SetException(new InvalidOperationException());
        check(!Start(all, Engine.Mtr) && native == 1, "synchronous failure never double starts");
        mtr.Route = new();
        Start(all, Engine.Mtr);
        router.Reset(false);
        check(mtr.Stops == 1 && !router.RetainHandlers, "do not stop a reloaded MTR");
        Start(all, Engine.Mtr);
        router.Reset(true);
        check(mtr.Stops == 2, "unload stops owned live MTR route");

        check(Start(pair, Engine.Mtr) && native == 2, "MTR as bridge host");
        finding = true;
        Tick();
        check(router.Observe(true) && !Start(pair, Engine.Navex), "bridge planning is busy");
        finding = false;
        running = true;
        Stop("other");
        check(router.Observe(false) && bridgeStops == 0, "foreign bridge cancel ignored");
        Stop(); Stop();
        Tick();
        check(bridgeStops == 1 && !router.RetainHandlers, "missing CancelAll translated to bridge Stop once");
        check(Start(pair, Engine.Navex) && nav.Current == 1 && native == 2, "Navex on MTR bridge");
        Stop(); Stop();
        Tick();
        check(nav.Current == 0 && bridgeStops == 1 && stops == 0, "stop delegated Navex only");
        nav.ReadyNow = false;
        check(Start(pair, Engine.Navex) && native == 3, "Navex fallback goes to MTR bridge");
        Stop();
        Tick();
        check(bridgeStops == 2 && stops == 0, "own fallback and stop through bridge");
    }

    private sealed class TestChannel
    {
        public Action? Action { get; set; }
        public Func<bool>? Func { get; set; }
    }

    private sealed class FakeMtr : IMtr
    {
        public TaskCompletionSource Route = new();
        public TaskCompletionSource<Vector3[]> Path = new();
        public Request Request;
        public CancellationToken Token;
        public bool ReadyNow = true;
        public bool Busy { get; set; }
        public bool Moving { get; set; }
        public int Starts, Stops;
        public (Vector3, bool, float) Last;
        public bool Ready(bool? fly) => ReadyNow;
        public Task<Vector3[]> Calculate(Request request, CancellationToken token)
        {
            Request = request;
            Token = token;
            return Path.Task;
        }
        public Task Start(Vector3 dest, bool fly, float range)
        {
            Last = (dest, fly, range);
            Starts++;
            return Route.Task;
        }
        public void Stop() => Stops++;
    }

    private sealed class FakeNav : IMoves
    {
        public bool ReadyNow = true;
        public long Epoch => 1;
        public ulong Current { get; set; }
        public bool Ready(Travel mode) => ReadyNow;
        public ulong Start(Vector3 dest, Travel mode, float tolerance) => Current = 1;
        public MoveStep Step(ulong id) => new(1, false);
        public void Pause(bool paused) { }
        public void Release(ulong id) => Current = 0;
    }
}
