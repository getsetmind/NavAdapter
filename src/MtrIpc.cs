using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using MeshStatus = (uint Territory, bool Ground, bool Flight, bool Jumps, bool Building, float Progress);

namespace NavAdapter;

// Only the local endpoints are used. The original caller supplied a point in
// the current zone, never permission to change zones or pay for a teleport.
internal sealed class MtrIpc(IDalamudPluginInterface pi, IClientState client) : IMtr
{
    private readonly Func<bool> ready = pi.GetIpcSubscriber<bool>("MappingTheRealm.IsReady").InvokeFunc;
    private readonly Func<MeshStatus> mesh = pi.GetIpcSubscriber<MeshStatus>("MappingTheRealm.GetMeshStatus").InvokeFunc;
    private readonly Func<bool> pathing = pi.GetIpcSubscriber<bool>("MappingTheRealm.IsPathing").InvokeFunc;
    private readonly Func<bool> moving = pi.GetIpcSubscriber<bool>("MappingTheRealm.IsMoving").InvokeFunc;
    private readonly Func<bool> finding = pi.GetIpcSubscriber<bool>("MappingTheRealm.IsPathfinding").InvokeFunc;
    private readonly Func<Vector3, Vector3, bool, CancellationToken, Task<Vector3[]>> calculate =
        pi.GetIpcSubscriber<Vector3, Vector3, bool, CancellationToken, Task<Vector3[]>>("MappingTheRealm.CalculatePath").InvokeFunc;
    private readonly Func<Vector3, bool, Task> move =
        pi.GetIpcSubscriber<Vector3, bool, Task>("MappingTheRealm.MoveTo").InvokeFunc;
    private readonly Func<uint, Vector3, float, bool, LocalOptions, Task> area =
        pi.GetIpcSubscriber<uint, Vector3, float, bool, LocalOptions, Task>("MappingTheRealm.PathToArea").InvokeFunc;
    private readonly Action stop = pi.GetIpcSubscriber<object>("MappingTheRealm.Stop").InvokeAction;

    public bool Ready(bool? fly)
    {
        if (!ready()) return false;
        var status = mesh();
        return status.Territory == client.TerritoryType && status.Territory != 0 &&
            (fly switch { true => status.Flight, false => status.Ground, _ => status.Ground || status.Flight });
    }

    public bool Busy => pathing() || moving() || finding();
    public bool Moving => moving();
    public Task<Vector3[]> Calculate(Request r, CancellationToken token) => calculate(r.From, r.To, r.Fly, token);
    public Task Start(Vector3 point, bool fly, float range) => range > 0
        ? area(client.TerritoryType, point, range, true, new LocalOptions(fly))
        : move(point, fly);
    public void Stop() => stop();

    // Dalamud converts IPC DTOs between plugin load contexts by JSON property name.
    // PathToArea accepts a 3D radius but no fly argument. Limit its travel policy.
    private sealed class LocalOptions(bool fly)
    {
        public bool StayInZone => true;
        public bool UseAetherytes => false;
        public bool UseAethernet => false;
        public bool UseWarps => false;
        public bool UseChocoboPorter => false;
        public bool UseFlight => fly;
        public bool UseMount => fly;
        public bool QueueIfBusy => false;
        public bool ReplaceOwnRoute => false;
    }
}
