using System.Numerics;
using Dalamud.Plugin.Ipc;
using Route = System.Threading.Tasks.Task<System.Collections.Generic.List<System.Numerics.Vector3>>;

namespace NavAdapter;

public sealed partial class Plugin
{
    private const string Prefix = "vnavmesh.";
    private int queryGeneration;
    private bool NavexOnly => standalone && !backends.NavReborn && !backends.Ariadne && !backends.Mtr;
    private Engine StandaloneEngine(string? caller)
    {
        var selected = config.Select(caller);
        return selected != Engine.Vnavmesh && backends.Loaded(selected) ? selected : Engine.Navex;
    }

    private bool Serving => CanRoute && standalone;
    private bool Accepting => Serving && config.Standalone && inWorld.Get();

    // Attach rolls back every claim, including the last one, on failure.
    private void Publish<T>(ICallGateProvider gate, Action<T> register, T handler) where T : Delegate
    {
        var slot = new PublishedSlot<T>(gate, register,
            handler.Method.ReturnType == typeof(void) ? gate.UnregisterAction : gate.UnregisterFunc, handler);
        slots.Add(slot);
        slot.Publish();
    }

    private void Getter<T>(string name, Func<T> read)
    {
        var gate = pi.GetIpcProvider<T>(Prefix + name);
        Publish(gate, gate.RegisterFunc, read);
    }

    private static string? Caller(ICallGateProvider provider) => provider.GetContext()?.SourcePlugin?.InternalName;

    private void RecordStandalone(string? name, IpcUsage request)
    {
        if (usage.Record(name, request)) rowsDirty = true;
        last = $"{name ?? "?"} -> {(request == IpcUsage.Waypoints ? Engine.Navex : StandaloneEngine(name))}";
    }

    private Route FindStandalone(ICallGateProvider source, Request request, CancellationToken token = default)
    {
        // Capture the IPC caller before switching threads. Never let a queued call
        // start on a replacement provider after a plugin reload.
        string? caller = Caller(source);
        int generation = Volatile.Read(ref queryGeneration);
        Route Start()
        {
            if (!Accepting || generation != Volatile.Read(ref queryGeneration))
                return Task.FromCanceled<List<Vector3>>(new CancellationToken(true));
            RecordStandalone(caller, IpcUsage.Pathfind);
            if (bench.Active && bench.Kind == BenchKind.Paths) bench.Cancel("external_query");
            Route DefaultPath() => planner.Start(request, token, null);
            var selected = StandaloneEngine(caller);
            if (selected == Engine.Mtr) return queries.Start(request, token, DefaultPath);
            return engines.TryGetValue(selected, out var engine)
                ? direct.Start(engine, caller, request, token, DefaultPath) : DefaultPath();
        }
        return framework.IsInFrameworkUpdateThread ? Start() : framework.RunOnTick<List<Vector3>>(Start);
    }

    private bool StartStandalone(ICallGateProvider source, Vector3 destination, bool fly, float range)
    {
        if (!Accepting || (bench.Active && bench.Kind == BenchKind.Move)) return false;
        if (bench.Active && bench.Kind == BenchKind.Paths) bench.Cancel("external_move");
        string? caller = Caller(source);
        RecordStandalone(caller, IpcUsage.SimpleMove);
        return router!.Start(backends, StandaloneEngine(caller), caller, destination, fly, range, config.Options(caller), null);
    }

    private void AttachStandalone()
    {
        NavexPlans.CheckStandaloneApi(pi);
        var basic = pi.GetIpcProvider<Vector3,Vector3,bool,Route>(Prefix + "Nav.Pathfind");
        Publish<Func<Vector3,Vector3,bool,Route>>(basic, basic.RegisterFunc,
            (a,b,fly) => FindStandalone(basic, new(a,b,fly,0)));
        var range = pi.GetIpcProvider<Vector3,Vector3,bool,float,Route>(Prefix + "Nav.PathfindWithTolerance");
        Publish<Func<Vector3,Vector3,bool,float,Route>>(range, range.RegisterFunc,
            (a,b,fly,r) => FindStandalone(range, new(a,b,fly,r)));
        var ct = pi.GetIpcProvider<Vector3,Vector3,bool,CancellationToken,Route>(Prefix + "Nav.PathfindCancelable");
        Publish<Func<Vector3,Vector3,bool,CancellationToken,Route>>(ct, ct.RegisterFunc,
            (a,b,fly,t) => FindStandalone(ct, new(a,b,fly,0), t));

        var to = pi.GetIpcProvider<Vector3,bool,bool>(Prefix + "SimpleMove.PathfindAndMoveTo");
        Publish<Func<Vector3,bool,bool>>(to, to.RegisterFunc,
            (p,fly) => StartStandalone(to, p, fly, 0));
        var close = pi.GetIpcProvider<Vector3,bool,float,bool>(Prefix + "SimpleMove.PathfindAndMoveCloseTo");
        Publish<Func<Vector3,bool,float,bool>>(close, close.RegisterFunc,
            (p,fly,r) => StartStandalone(close, p, fly, r));
        bool Finding() => Serving && router!.Observe(true);
        Getter("SimpleMove.PathfindInProgress", Finding);
        Getter("Path.IsRunning", () => Serving && router!.Observe(false));
        int InFlight() => Serving ? Pending + (Finding() ? 1 : 0) : 0;
        Getter("Nav.PathfindInProgress", () => InFlight() > 0);
        Getter("Nav.PathfindNumQueued", () => Math.Max(0, InFlight() - 1));

        var cancel = pi.GetIpcProvider<object>(Prefix + "Nav.PathfindCancelAll");
        Publish<Action>(cancel, cancel.RegisterAction, () =>
        {
            if (!Serving || (bench.Active && bench.Kind == BenchKind.Move)) return;
            Interlocked.Increment(ref queryGeneration);
            planner.Reset(true);
            queries.Reset();
            direct.Cancel(Caller(cancel));
            router!.Stop(Caller(cancel), static () => { });
        });
        var stop = pi.GetIpcProvider<object>(Prefix + "Path.Stop");
        Publish<Action>(stop, stop.RegisterAction, () =>
        {
            if (Serving && !(bench.Active && bench.Kind == BenchKind.Move)) router!.Stop(Caller(stop), static () => { });
        });

        AttachWaypoints();
        AttachGeometry();
        bool Reload(bool cached) => Accepting && !InUse &&
            transport.Current == 0 && transport.Reload(cached);
        Getter("Nav.Reload", () => Reload(true));
        Getter("Nav.Rebuild", () => Reload(false));
        Getter("Nav.BuildProgress", () => Serving ? transport.Progress() : -1f);
        // Publish readiness last. The native readiness subscriber would recurse here.
        var ready = pi.GetIpcProvider<bool>(Prefix + "Nav.IsReady");
        Publish<Func<bool>>(ready, ready.RegisterFunc, () =>
        {
            if (!Accepting) return false;
            var selected = StandaloneEngine(Caller(ready));
            if (selected == Engine.Mtr) return mtr.Ready(null);
            return engines.TryGetValue(selected, out var directEngine) ? directEngine.Ready(null) : transport.ReadyForAll.Get();
        });
    }

    private void AttachWaypoints()
    {
        var path = pi.GetIpcProvider<List<Vector3>,bool,object>(Prefix + "Path.MoveTo");
        Publish<Action<List<Vector3>,bool>>(path, path.RegisterAction, (points, fly) =>
        {
            if (!Accepting || (bench.Active && bench.Kind == BenchKind.Move) || router!.OtherMove != null)
                throw new InvalidOperationException("Path.MoveTo unavailable");
            if (bench.Active && bench.Kind == BenchKind.Paths) bench.Cancel("external_move");
            string? caller = Caller(path);
            RecordStandalone(caller, IpcUsage.Waypoints);
            moves.Follow(caller, points, fly);
        });
        Getter("Path.NumWaypoints", () => Serving ? moves.WaypointCount() : 0);
        Getter<List<Vector3>>("Path.ListWaypoints", () => Serving ? moves.Waypoints() : []);
        Getter("Path.GetMovementAllowed", () => Serving && moves.MovementAllowed);
        var allowed = pi.GetIpcProvider<bool,object>(Prefix + "Path.SetMovementAllowed");
        Publish<Action<bool>>(allowed, allowed.RegisterAction, v =>
        {
            if (Serving) moves.SetMovementAllowed(Caller(allowed), v);
        });
        Getter("Path.GetTolerance", () => moves.Tolerance);
        var tolerance = pi.GetIpcProvider<float,object>(Prefix + "Path.SetTolerance");
        Publish<Action<float>>(tolerance, tolerance.RegisterAction, v =>
        {
            if (Accepting) moves.Tolerance = v;
        });
    }

    private void AttachGeometry()
    {
        var query = new Geometry(transport.Nearest, transport.Connected, () => objects.LocalPlayer?.Position);
        bool Available() => Accepting && transport.Ground.Get();
        foreach (bool reachable in new[] { false, true })
        {
            var name = reachable ? "Query.Mesh.NearestPointReachable" : "Query.Mesh.NearestPoint";
            var gate = pi.GetIpcProvider<Vector3,float,float,Vector3?>(Prefix + name);
            Publish<Func<Vector3,float,float,Vector3?>>(gate, gate.RegisterFunc,
                (p,xz,y) => Available() ? query.Nearest(p,xz,y,reachable) : null);
        }
        var floor = pi.GetIpcProvider<Vector3,bool,float,Vector3?>(Prefix + "Query.Mesh.PointOnFloor");
        Publish<Func<Vector3,bool,float,Vector3?>>(floor, floor.RegisterFunc,
            (p,allow,xz) => Available() ? query.Floor(p,allow,xz) : null);
        Getter("Query.Mesh.FlagToPoint", () => Accepting ? transport.Flag() : null);
    }
}
