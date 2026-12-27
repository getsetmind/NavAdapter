using NavAdapter;
using System.Numerics;

internal static class BenchmarkTests
{
    public static void Run(Action<bool, string> check)
    {
        var origin = new Vector3(3, 2, 1);
        check(Benchmark.TryParse(["ground", "6.5", "4", "2"], origin, out var parsed, out int n) &&
            parsed == new Request(origin, new(6.5f, 4, 2), false, 0) && n == 5, "fixed origin and default repetitions");
        check(Benchmark.TryParse(["flight", "3", "2", "1", "6", "2", "1", "10"], null, out parsed, out n) &&
            parsed == new Request(origin, new(6, 2, 1), true, 0) && n == 10, "explicit 3D endpoints");
        check(!Benchmark.TryParse(["flight", "0", "NaN", "3"], origin, out _, out _) &&
              !Benchmark.TryParse(["flight", "0", "2", "3", "51"], origin, out _, out _) &&
              !Benchmark.TryParse(["flight", "0", "2", "3", "0"], origin, out _, out _) &&
              !Benchmark.TryParse(["hybrid", "0", "2", "3"], origin, out _, out _) &&
              !Benchmark.TryParse(["ground", "0", "2", "3"], null, out _, out _), "reject ambiguous or invalid inputs");

        var host = new Host { Position = origin };
        int reports = 0, warnings = 0;
        var b = new Benchmark(host, () => host.Time, _ => reports++, _ => warnings++);
        void Tick(double dt = 1) { host.Time += dt; b.Tick(); }
        void Finish()
        {
            for (int i = 0; i < 200 && b.Active; i++) Tick();
            if (b.Active) throw new Exception("test benchmark did not finish");
        }

        b.Paths(parsed, 5);
        host.Position = Vector3.Zero;
        Finish();
        check(b.Rows.Count == 30 && host.Inputs.Count == 30 && host.Inputs.All(x => x == parsed) &&
              host.Moves == 0 && reports == 1, "identical coordinates and mode even if the player moves, no movement issued");
        check(b.Rows.Take(5).All(x => x.Round == 0) && b.Summary().Count(x => x.Contains("5/5")) == 5,
              "warmup excluded from all five summaries");
        check(Enumerable.Range(0, 5).All(i => b.Rows.Skip(5).Where((_, j) => j % 5 == i).Select(x => x.Engine).Distinct().Count() == 5),
              "balanced positions across five rounds");
        check(b.Rows.All(s => s.Length == 3 && s.Error == 0 && s.Points == 1 && s.Outcome == "ok" && s.Frames == 1),
              "length includes start, no artificial segment to destination");
        check(b.Csv().Count() == 31 && b.Csv().All(line => line.Split(',').Length == 20), "CSV with every sample");
        check(Benchmark.Percentile([2, 4, 1, 5, 3], .5) == 3 && Benchmark.Percentile([2, 4, 1, 5, 3], .95) == 5, "nearest rank percentiles");

        using (var emptySource = new CancellationTokenSource())
        {
            var empty = new TaskProbe<Vector3[]>(Task.FromResult<Vector3[]>(null!), emptySource);
            check(empty.Poll(out var pts0) && pts0 == null, "null result does not wait until timeout");
        }

        host.Missing = Engine.Navex;
        host.Cold = Engine.Mtr;
        host.Answer = e => e switch
        {
            Engine.NavReborn => [new(4, 2, 1)],
            Engine.Ariadne => [new(float.NaN)],
            _ => []
        };
        host.Inputs.Clear();
        b.Paths(parsed, 1);
        Finish();
        check(host.Inputs.Count == 6 && b.Rows.Count(s => s.Outcome == "missing") == 2 &&
            b.Rows.Count(s => s.Outcome == "not_ready") == 2, "missing and unready never substituted");
        check(b.Rows.Count(s => s.Outcome == "invalid") == 2 && b.Rows.Count(s => s.Outcome == "empty") == 2 &&
            b.Rows.Count(s => s.Outcome == "short" && s.Error == 2 && s.Length == 1) == 2 &&
            !b.Summary().Any(x => x.Contains("p50")), "short paths and invalid samples do not lower latency stats");
        host.Missing = host.Cold = null;
        host.Answer = _ => [parsed.To];
        host.Hang = true;
        b.Paths(parsed, 1);
        Tick(); Tick(30000);
        check(b.Rows.Single().Outcome == "timeout" && host.Last!.Finished, "timeout releases request before continuing");
        Tick();
        b.Cancel("stopped");
        check(!b.Active && host.Last!.Finished && b.Rows.Last().Outcome == "stopped", "stop cancels in-flight path");
        b.Paths(parsed, 1);
        Tick();
        host.Zone++;
        Tick();
        check(!b.Active && b.Result.Contains("zone_changed") && !b.CanMove, "zone switch invalidates path benchmark");

        host.Cold = Engine.Ariadne;
        b.WatchReady(false);
        Tick(200);
        check(b.Kind == BenchKind.WaitingForZone && b.Rows.Count == 0, "ready timer waits for another zone");
        host.Zone++;
        Tick();
        check(b.Kind == BenchKind.Ready && b.Rows.Count == 4 && b.Rows.All(x => x.Ms == 0), "ready timer shares zone epoch");
        host.Cold = null;
        Tick(500);
        check(!b.Active && b.Rows.Last().Ms == 500, "report time to observed readiness");
        host.Hang = false;
        b.Paths(parsed, 1);
        Finish();
        string pathId = b.Csv().Last().Split(',')[19];
        check(!b.Drive(Engine.Navex) && host.Moves == 0, "reject movement away from origin");
        host.Position = origin;
        check(b.Drive(Engine.Navex) && host.Moves == 1 && host.Selected == Engine.Navex, "explicit movement only");
        host.Running = true;
        Tick(3100); Tick(3000);
        host.Position = parsed.To;
        host.Running = false;
        Tick();
        check(b.Rows.Single() is { Outcome: "arrived", Stalls: 1, Length: 3 } && host.Stops == 0, "count a single stall and actual arrival");
        host.Position = origin + new Vector3(.25f, 0, 0);
        b.Drive(Engine.Navex);
        Tick();
        check(b.Csv().Last().Split(',')[19] == pathId && b.Rows.Single() is { Round: 2, StartError: .25f }
            && b.Summary().Any(s => s.Contains("arrived=1/2 stalls=1")), "matched trials count arrivals and starting error");
        host.Position = origin;
        b.Drive(Engine.Mtr);
        Tick();
        check(b.Rows.Single().Outcome == "short", "idle before reaching goal is not arrival");
        b.Drive(Engine.Ariadne);
        b.Cancel("user");
        check(host.Stops == 1 && b.Rows.Single().Outcome == "user", "abort movement explicitly");
        b.Drive(Engine.NavReborn);
        b.Cancel("unloaded", e => e != Engine.NavReborn);
        check(host.Stops == 1, "do not invoke newly loaded provider to cancel old movement");
        host.Running = true;
        b.Drive(Engine.NavReborn);
        Tick(180001);
        check(host.Stops == 2 && b.Rows.Single().Outcome == "timeout", "bounded motion trial");

        var plans = new FakePlans();
        var probe = new PlanProbe(plans, parsed);
        check(!probe.Poll(out _), "Navex benchmark waits for plan");
        plans.Next = new(2, 1, [parsed.To]);
        check(probe.Poll(out var pts) && pts!.Single() == parsed.To, "Navex returns original points");
        probe.Finish(true);
        check(plans.Released == 1 && plans.Canceled == 0, "release completed benchmark plan");
        new PlanProbe(plans, parsed).Finish(true);
        check(plans.Released == 2 && plans.Canceled == 1, "cancel incomplete plan");
        probe = new PlanProbe(plans, parsed);
        plans.Epoch++;
        probe.Finish(true);
        check(plans.Released == 2 && plans.Canceled == 1 && warnings == 0, "no release after Navex session change");
    }

    private sealed class FakeProbe(Host host, Engine engine) : IProbe
    {
        private bool pending = true;
        public bool Finished;
        public bool Poll(out IReadOnlyList<Vector3>? points)
        {
            points = pending || host.Hang ? null : host.Answer(engine);
            pending = false;
            return points != null;
        }
        public void Finish(bool providerAlive) => Finished = true;
    }

    private sealed class Host : IBenchHost
    {
        public uint Zone { get; set; } = 50;
        public Vector3? Position { get; set; }
        public double Time;
        public List<Request> Inputs = [];
        public int Moves, Stops;
        public bool Running, Hang;
        public Engine? Missing, Cold, Selected;
        public FakeProbe? Last;
        public Func<Engine, Vector3[]> Answer = _ => [new(6, 2, 1)];
        public bool Available(Engine e) => e != Missing;
        public bool Ready(Engine e, bool fly) => e != Cold;
        public IProbe Query(Engine engine, Request r)
        {
            if (Last is { Finished: false }) throw new Exception("concurrent benchmark");
            Inputs.Add(r);
            return Last = new FakeProbe(this, engine);
        }
        public bool Move(Engine e, Request r) { Moves++; Selected = e; return true; }
        public (bool Planning, bool Running) Motion() => (false, Running);
        public void StopMove(Engine e) => Stops++;
    }
}
