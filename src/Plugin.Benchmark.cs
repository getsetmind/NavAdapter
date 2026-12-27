using System.Diagnostics;
using System.Numerics;
using Dalamud.Plugin.Services;
using Route = System.Threading.Tasks.Task<System.Collections.Generic.List<System.Numerics.Vector3>>;

namespace NavAdapter;

public sealed partial class Plugin
{
    private const string BenchOwner = "NavAdapter.Benchmark";
    private const string BenchHelp = "/navadapter bench ui | mark | ground|flight mark [rounds] | ground|flight [fromX fromY fromZ] X Y Z [rounds] | ready ground|flight | move <engine> | status | stop";
    private (uint Zone, Vector3 Position)? markedGoal;
    private readonly Benchmark bench;
    private readonly IObjectTable objects;
    private Func<bool>? hostReady;
    private Func<Vector3, Vector3, bool, CancellationToken, Route>? hostQuery;
    private Func<Vector3, bool, bool>? hostMove;
    private Action? hostStop, hostCancel;
    private static double Clock() => Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency);

    private static int ChangedFlag(Engine engine) => engine switch
    {
        Engine.Navex => NavexChanged,
        Engine.NavReborn => RebornChanged,
        Engine.Ariadne => AriadneChanged,
        Engine.Mtr => MtrChanged,
        _ => VnavChanged
    };

    uint IBenchHost.Zone => client.TerritoryType;
    Vector3? IBenchHost.Position => objects?.LocalPlayer?.Position;
    bool IBenchHost.Available(Engine engine) => backends.Loaded(engine) &&
        (engine != Engine.Vnavmesh || (!minimal && !standalone && !backends.Bridge && hostReady != null));

    bool IBenchHost.Ready(Engine engine, bool fly) => engine switch
    {
        Engine.Vnavmesh => hostReady!(),
        Engine.Mtr => mtr.Ready(fly),
        Engine.Navex => transport.Ready(fly),
        _ => engines[engine].Ready(fly)
    };

    // Use the saved vnavmesh delegate, never the routed channel. Do not run the
    // normal planner or readiness fallbacks: either would mislabel a result.
    IProbe IBenchHost.Query(Engine engine, Request r)
    {
        if (engine == Engine.Navex) return new PlanProbe(transport, r);
        var cts = new CancellationTokenSource();
        try
        {
            if (engine == Engine.Mtr) return new TaskProbe<Vector3[]>(mtr.Calculate(r, cts.Token), cts);
            var task = engine == Engine.Vnavmesh ? hostQuery!(r.From, r.To, r.Fly, cts.Token)
                : engines[engine].Calculate(r, cts.Token);
            return new TaskProbe<List<Vector3>>(task, cts);
        }
        catch { cts.Dispose(); throw; }
    }

    bool IBenchHost.Move(Engine engine, Request r) =>
        router!.Start(backends, engine, BenchOwner, r.To, r.Fly, 0, default,
            () => hostMove!(r.To, r.Fly), strict: true);

    (bool Planning, bool Running) IBenchHost.Motion() => (router!.Observe(true), router.Observe(false));

    void IBenchHost.StopMove(Engine engine)
    {
        if (engine == Engine.Vnavmesh)
        {
            // vnavmesh Path.Stop does not cancel an in-flight SimpleMove query.
            try { if (router!.Observe(true)) hostCancel!(); }
            finally { hostStop!(); }
        }
        else router!.Stop(BenchOwner, () => { });
    }

    private void BenchmarkCommand(string[] args)
    {
        if (args is [] or ["help"]) { chat.Print(BenchHelp); return; }
        if (args is ["status"] or ["results"])
        {
            foreach (var line in bench.Summary()) chat.Print(line);
            return;
        }
        if (!framework.IsInFrameworkUpdateThread || Volatile.Read(ref changed) != 0)
        {
            chat.Print("Navigation plugins are changing. Try again after the next frame.");
            return;
        }
        if (args is ["stop" or "cancel"])
        {
            if (bench.Active) bench.Cancel("stopped");
            else chat.Print("No benchmark is running.");
            return;
        }
        if (InUse) { chat.Print("Another request is active. " + bench.Status); return; }
        if (client.TerritoryType == 0 || !inWorld.Get()) { chat.Print("Enter a zone first."); return; }
        try
        {
            if (config.Disabled)
            {
                chat.Print("Routing is off. Choose a default engine before benchmarking.");
                return;
            }
            if (args is ["mark"])
            {
                if (objects?.LocalPlayer?.Position is not { } goal || !Benchmark.Finite(goal))
                {
                    chat.Print("No player position available.");
                    return;
                }
                markedGoal = (client.TerritoryType, goal);
                chat.Print($"Goal {goal} saved. Return to the start and run /navadapter bench ground mark or flight mark.");
                return;
            }
            if (args is ["ground" or "flight", "mark", .. var count] && count.Length <= 1)
            {
                if (markedGoal is not { } mark || mark.Zone != client.TerritoryType)
                {
                    chat.Print("Stand at the goal in this zone and run /navadapter bench mark first.");
                    return;
                }
                var p = mark.Position;
                args = [args[0], .. FormattableString.Invariant($"{p.X:R} {p.Y:R} {p.Z:R}").Split(' '), .. count];
            }
            Attach(true);
            if (!enabled || slots.Exists(s => !s.Active))
            {
                chat.Print("No consistent IPC host. Check vnavmesh, MTR and Ariadne compatibility settings.");
                return;
            }
            if (args is ["ready", "ground" or "flight"])
            {
                bench.WatchReady(args[1] == "flight");
                chat.Print("Timing readiness on the next zone change. /navadapter bench stop cancels.");
                return;
            }
            if (router!.Busy(backends)) { chat.Print("Navigation is busy. Wait for movement and queries to finish."); return; }
            if (args is ["move", var name] && Routing.Parse(name) is { } selected)
            {
                if (bench.Drive(selected))
                    chat.Print($"Moving with {selected}. /navadapter bench stop to stop.");
                else chat.Print($"Move rejected. Run a path benchmark, return within {Benchmark.StartRadius}y of {bench.Route.From}, and check {selected} readiness and settings.");
                return;
            }
            if (!Benchmark.TryParse(args, args.Length >= 7 ? null : objects?.LocalPlayer?.Position, out var route, out var rounds))
            {
                chat.Print(BenchHelp);
                return;
            }
            bench.Paths(route, rounds);
            chat.Print($"Fixed path {route.From} -> {route.To}, {rounds} rounds + warmup. No movement.");
        }
        catch (Exception ex)
        {
            Warn(ex);
            chat.Print("Benchmark not started. Check /xllog.");
        }
    }

    private void Report(Benchmark result)
    {
        benchSummary = result.Summary().ToArray();
        foreach (var line in benchSummary) chat.Print(line);
        if (result.Rows.Count == 0) return;
        try
        {
            var directory = Path.Combine(pi.GetPluginConfigDirectory(), "benchmarks");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}Z-{result.Kind}.csv");
            File.WriteAllLines(path, result.Csv());
            chat.Print($"CSV {path}");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Could not save benchmark CSV.");
            chat.Print("Could not save CSV. See /navadapter bench results.");
        }
    }
}
