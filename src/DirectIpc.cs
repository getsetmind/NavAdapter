using System.Numerics;
using Dalamud.Plugin;
using Route = System.Threading.Tasks.Task<System.Collections.Generic.List<System.Numerics.Vector3>>;

namespace NavAdapter;

internal sealed class DirectIpc : IDirect
{
    public Engine Name { get; }
    private readonly Func<bool> ready, planning, running;
    private readonly Func<bool>? volume, teleport, preferFlight, steering;
    private readonly Func<Vector3, Vector3, bool, Route> path;
    private readonly Func<Vector3, Vector3, bool, float, Route> inRange;
    private readonly Func<Vector3, Vector3, bool, CancellationToken, Route>? cancelable;
    private readonly Func<Vector3, bool, bool> start;
    private readonly Func<Vector3, bool, float, bool> close;
    private readonly Action stop;

    public DirectIpc(IDalamudPluginInterface pi, Engine name)
    {
        Name = name;
        bool nr = name == Engine.NavReborn;
        string Key(string reborn, string ariadne) => nr ? "NavReborn." + reborn : "Ariadne." + ariadne;
        ready = pi.GetIpcSubscriber<bool>(Key("Mesh.IsReady", "Nav.IsReady")).InvokeFunc;
        planning = pi.GetIpcSubscriber<bool>(Key("Move.IsPathfinding", "SimpleMove.PathfindInProgress")).InvokeFunc;
        running = pi.GetIpcSubscriber<bool>(Key("Move.IsFollowing", "Path.IsRunning")).InvokeFunc;
        path = pi.GetIpcSubscriber<Vector3, Vector3, bool, Route>(Key("Pathfind.Compute", "Nav.Pathfind")).InvokeFunc;
        inRange = pi.GetIpcSubscriber<Vector3, Vector3, bool, float, Route>(
            Key("Pathfind.ComputeInRange", "Nav.PathfindWithTolerance")).InvokeFunc;
        start = pi.GetIpcSubscriber<Vector3, bool, bool>(Key("Move.To", "SimpleMove.PathfindAndMoveTo")).InvokeFunc;
        close = pi.GetIpcSubscriber<Vector3, bool, float, bool>(Key("Move.ToInRange", "SimpleMove.PathfindAndMoveCloseTo")).InvokeFunc;
        stop = pi.GetIpcSubscriber<object>(Key("Move.Stop", "Path.Stop")).InvokeAction;
        if (nr)
        {
            volume = pi.GetIpcSubscriber<bool>("NavReborn.Mesh.HasVolume").InvokeFunc;
            cancelable = pi.GetIpcSubscriber<Vector3, Vector3, bool, CancellationToken, Route>(
                "NavReborn.Pathfind.ComputeCancelable").InvokeFunc;
        }
        else
        {
            teleport = pi.GetIpcSubscriber<bool>("Ariadne.SimpleMove.GetUseAetherytes").InvokeFunc;
            preferFlight = pi.GetIpcSubscriber<bool>("Ariadne.SimpleMove.GetPreferFlying").InvokeFunc;
            steering = pi.GetIpcSubscriber<bool>("Ariadne.Path.IsSteering").InvokeFunc;
        }
    }

    public bool Ready(bool? fly) => ready() && (fly != true || volume == null || volume());
    public bool Planning => planning();
    public bool Running => running() || steering?.Invoke() == true;
    public Route Calculate(Request r, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (r.Range > 0) return inRange(r.From, r.To, r.Fly, r.Range);
        if (cancelable != null && token.CanBeCanceled) return cancelable(r.From, r.To, r.Fly, token);
        return path(r.From, r.To, r.Fly);
    }

    public bool Start(Vector3 dest, bool fly, float range)
    {
        // Never override another plugin's session-wide settings, even temporarily.
        if (teleport?.Invoke() == true || (!fly && preferFlight?.Invoke() == true))
            throw new InvalidOperationException("Disable Ariadne's Use aetherytes and Prefer flying for local moves.");
        return range > 0 ? close(dest, fly, range) : start(dest, fly);
    }
    public void Stop() => stop();
}
