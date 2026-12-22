using System.Numerics;
using Dalamud.Plugin;
using PlanInfo = (int State, int Status, int Step, int Total, int Action, System.Numerics.Vector3? Destination, System.Collections.Generic.List<System.Numerics.Vector3> Points);

namespace NavAdapter;

internal sealed class NavexPlans(IDalamudPluginInterface pi, Func<long> frameStamp) : IPlans, IMoves
{
    // One check per attachment, not per call. Do not advertise compatibility with
    // an older Navex build missing an operation required by a published gate.
    internal static void CheckStandaloneApi(IDalamudPluginInterface plugin)
    {
        string[] functions =
        [
            "Nav.SessionEpoch", "Nav.IsReady", "Nav.IsGroundReady", "Nav.IsFlightReady",
            "Nav.GroundProgress", "Nav.FlightProgress", "Nav.Reload", "Nav.Rebuild",
            "Query.Ground.NearestPoint", "Query.Ground.IsConnected", "Query.ResolveFlag",
            "Plan.Create", "Plan.GetInfo", "Plan.Cancel", "Move.CurrentPlanID", "Move.To"
        ];
        foreach (var name in functions)
            if (!plugin.GetIpcSubscriber<object>("Navex." + name).HasFunction)
                throw new InvalidOperationException("Missing Navex." + name);
        foreach (var name in new[] { "Plan.Release", "Move.SetPaused" })
            if (!plugin.GetIpcSubscriber<object>("Navex." + name).HasAction)
                throw new InvalidOperationException("Missing Navex." + name);
    }

    private readonly Func<long> epoch = pi.GetIpcSubscriber<long>("Navex.Nav.SessionEpoch").InvokeFunc;
    internal readonly FrameFlag Ground = new(frameStamp, pi.GetIpcSubscriber<bool>("Navex.Nav.IsGroundReady").InvokeFunc);
    internal readonly FrameFlag Flight = new(frameStamp, pi.GetIpcSubscriber<bool>("Navex.Nav.IsFlightReady").InvokeFunc);
    internal readonly FrameFlag FlightSupported = new(frameStamp, pi.GetIpcSubscriber<bool>("Navex.Nav.IsFlightSupported").InvokeFunc);
    internal readonly FrameFlag Native = new(frameStamp, pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").InvokeFunc);
    internal readonly FrameFlag ReadyForAll = new(frameStamp, pi.GetIpcSubscriber<bool>("Navex.Nav.IsReady").InvokeFunc);
    private readonly Func<float> groundProgress = pi.GetIpcSubscriber<float>("Navex.Nav.GroundProgress").InvokeFunc;
    private readonly Func<float> flightProgress = pi.GetIpcSubscriber<float>("Navex.Nav.FlightProgress").InvokeFunc;
    private readonly Func<bool> reload = pi.GetIpcSubscriber<bool>("Navex.Nav.Reload").InvokeFunc;
    private readonly Func<bool> rebuild = pi.GetIpcSubscriber<bool>("Navex.Nav.Rebuild").InvokeFunc;
    internal readonly Func<Vector3,Vector3,Vector3?> Nearest =
        pi.GetIpcSubscriber<Vector3,Vector3,Vector3?>("Navex.Query.Ground.NearestPoint").InvokeFunc;
    internal readonly Func<Vector3,Vector3,bool> Connected =
        pi.GetIpcSubscriber<Vector3,Vector3,bool>("Navex.Query.Ground.IsConnected").InvokeFunc;
    internal readonly Func<Vector3?> Flag = pi.GetIpcSubscriber<Vector3?>("Navex.Query.ResolveFlag").InvokeFunc;
    private readonly Action<bool> pause = pi.GetIpcSubscriber<bool,object>("Navex.Move.SetPaused").InvokeAction;
    private readonly Func<Vector3,Vector3,int,float,ulong> create =
        pi.GetIpcSubscriber<Vector3,Vector3,int,float,ulong>("Navex.Plan.Create").InvokeFunc;
    private readonly Func<ulong,PlanInfo> info = pi.GetIpcSubscriber<ulong,PlanInfo>("Navex.Plan.GetInfo").InvokeFunc;
    private readonly Func<ulong,bool> cancel = pi.GetIpcSubscriber<ulong,bool>("Navex.Plan.Cancel").InvokeFunc;
    private readonly Action<ulong> release = pi.GetIpcSubscriber<ulong,object>("Navex.Plan.Release").InvokeAction;
    private readonly Func<ulong> current = pi.GetIpcSubscriber<ulong>("Navex.Move.CurrentPlanID").InvokeFunc;
    private readonly Func<Vector3,int,float,ulong> move =
        pi.GetIpcSubscriber<Vector3,int,float,ulong>("Navex.Move.To").InvokeFunc;
    public ulong Current => current();
    public void Pause(bool paused) => pause(paused);
    public float Progress()
    {
        float ground = groundProgress(), flight = flightProgress();
        return ground < 0 ? flight : flight < 0 ? ground : Math.Min(ground, flight);
    }

    public bool Reload(bool useCache)
    {
        bool ok = useCache ? reload() : rebuild();
        Ground.Invalidate();
        Flight.Invalidate();
        FlightSupported.Invalidate();
        ReadyForAll.Invalidate();
        return ok;
    }
    public bool Ready(Travel mode) => mode switch
    {
        Travel.Hybrid => Ground.Get() || Flight.Get(),
        Travel.Ground => Ground.Get(),
        Travel.Flight => Flight.Get(),
        _ => false
    };

    public ulong Start(Vector3 destination, Travel mode, float tolerance) =>
        move(destination, mode switch
        {
            Travel.Hybrid => 0,
            Travel.Ground => 1,
            Travel.Flight => 2,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        }, tolerance);

    public MoveStep Step(ulong id)
    {
        var plan = info(id);
        // NavigationActionKind.Takeoff = 3, Fly = 4. DiveMove is a distinct action.
        return new(plan.State, plan.Action is 3 or 4, plan.Action switch
        {
            0 => "地上移動中", 1 => "ジャンプ中", 2 => "降下中", 3 => "離陸中",
            4 => "飛行中", 5 => "着陸中", 6 => "潜水中", 7 => "入水中", 8 => "浮上中",
            _ => "移動中"
        }, plan.Points);
    }
    public long Epoch => epoch();
    public bool Ready(bool fly) => (fly ? Flight : Ground).Get();
    public ulong Create(Request r) => create(r.From, r.To, r.Fly ? 2 : 1, r.Range);
    public Result Read(ulong id)
    {
        var p = info(id);
        return new(p.State, p.Status, p.Points);
    }
    public void Cancel(ulong id) => cancel(id);
    public void Release(ulong id) => release(id);
}
