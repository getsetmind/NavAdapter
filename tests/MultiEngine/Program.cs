// Runs the real Plugin and Dalamud call gates without a game or other plugins.
// All navigation endpoints are isolated test doubles. Do not load this as a plugin.
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Dalamud.Game.Command;
using Dalamud.Game.ClientState.Objects.SubKinds;
using NavAdapter;
using Route = System.Threading.Tasks.Task<System.Collections.Generic.List<System.Numerics.Vector3>>;

var dll = typeof(IDalamudPluginInterface).Assembly;
const string prefix = "Dalamud.Plugin.Ipc.Internal.";
var gateBase = dll.GetType(prefix + "CallGatePubSubBase", true)!;
var channelProperty = gateBase.GetProperty("Channel", BindingFlags.NonPublic | BindingFlags.Instance)!;
var channelType = channelProperty.PropertyType;
var channels = new Dictionary<string, object>();
object Channel(string key) => channels.TryGetValue(key, out var channel) ? channel :
    channels[key] = Activator.CreateInstance(channelType, key)!;
object Gate(string key, Type[] types)
{
    var type = dll.GetType(prefix + "CallGatePubSub`" + types.Length, true)!.MakeGenericType(types);
    var gate = RuntimeHelpers.GetUninitializedObject(type);
    channelProperty.SetValue(gate, Channel(key));
    return gate;
}
IExposedPlugin Exposed(string name) => Stub.Make<IExposedPlugin>((method, a) => method.Name switch
{
    "get_InternalName" => name,
    "get_IsLoaded" => true,
    _ => null
});
var loaded = new List<IExposedPlugin> { Exposed("Navex"), Exposed("MappingTheRealm"), Exposed("vnavmesh") };
var settings = new Settings
{
    Language = "en",
    Overrides = new() { ["oldplugin"] = true },
    Movement = new() { ["oldplugin"] = "hybrid mount" }
};
var testDir = Directory.CreateTempSubdirectory("NavAdapter-tests-");
Delegate? tick = null, changed = null;
CommandInfo? command = null;
var ui = Stub.Make<Dalamud.Interface.IUiBuilder>((_, _) => null);
var pi = Stub.Make<IDalamudPluginInterface>((m, a) =>
{
    switch (m.Name)
    {
        case "get_UiBuilder": return ui;
        case "GetPluginConfigDirectory": return testDir.FullName;
        case "GetPluginConfig": return settings;
        case "get_InstalledPlugins": return loaded;
        case "GetIpcProvider": case "GetIpcSubscriber": return Gate((string)a[0]!, m.GetGenericArguments());
        case "add_ActivePluginsChanged": changed = (Delegate)a[0]!; break;
    }
    return null;
});
var now = DateTime.UtcNow;
var fw = Stub.Make<IFramework>((m, a) =>
{
    if (m.Name == "get_LastUpdateUTC") return now;
    if (m.Name == "add_Update") tick = (Delegate)a[0]!;
    return m.Name == "get_IsInFrameworkUpdateThread" ? true : null;
});
var cmd = Stub.Make<ICommandManager>((m, a) =>
{
    if (m.Name == "AddHandler") command = (CommandInfo)a[1]!;
    return true;
});
int guards = 0;
var log = Stub.Make<IPluginLog>((m, a) =>
{
    if (a[0] is InvalidOperationException ex && ex.Message.StartsWith("Disable Ariadne"))
    {
        guards++;
        return null;
    }
    throw new Exception("Unexpected plugin log: " + string.Join(" ", a));
});
var chat = Stub.Make<IChatGui>((m, a) => null);
var client = Stub.Make<IClientState>((m, a) => m.Name == "get_TerritoryType" ? (uint)11 : null);
var position = Vector3.Zero;
var player = Stub.Make<IPlayerCharacter>((m, a) => m.Name == "get_Position" ? position : null);
var objects = Stub.Make<IObjectTable>((m, a) => m.Name == "get_LocalPlayer" ? player : null);
using var plugin = new Plugin(pi, fw, cmd, chat, log, Stub.Make<ICondition>((_, _) => false), objects, client);
const string v = "vnavmesh.", mtr = "MappingTheRealm.", nx = "Navex.";
const string path = "Nav.Pathfind", start = "SimpleMove.PathfindAndMoveTo", close = "SimpleMove.PathfindAndMoveCloseTo",
    cancel = "Nav.PathfindCancelAll", stop = "Path.Stop", finding = "SimpleMove.PathfindInProgress", running = "Path.IsRunning";
void Set(string key, Delegate? fn, string member = "Func") => channelType.GetProperty(member)!.SetValue(Channel(key), fn);
Delegate? Get(string key, string member = "Func") => (Delegate?)channelType.GetProperty(member)!.GetValue(Channel(key));
int checks = 0;
void Check(bool ok, string name) { if (!ok) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
void Tick() { now = now.AddMilliseconds(16); tick!.DynamicInvoke(fw); }
void Cmd(string s) => command!.Handler("/navadapter", s);
const BindingFlags methodFlags = BindingFlags.Instance | BindingFlags.NonPublic;
string caller = "Joe";
T Call<T>(string suffix, params object[] args)
{
    var c = Channel(v + suffix);
    var ctx = new IpcContext { SourcePlugin = Exposed(caller) };
    channelType.GetMethod("SetInvocationContext", methodFlags)!.Invoke(c, [ctx]);
    try
    {
        if (typeof(T) == typeof(object)) { channelType.GetMethod("InvokeAction", methodFlags)!.Invoke(c, [args]); return default!; }
        return (T)channelType.GetMethod("InvokeFunc", methodFlags)!.MakeGenericMethod(typeof(T)).Invoke(c, [args])!;
    }
    finally { channelType.GetMethod("ClearInvocationContext", methodFlags)!.Invoke(c, []); }
}
bool Start() => Call<bool>(start, Vector3.One, false);
void Stop() { Call<object>(cancel); Call<object>(stop); }
int nativeMoves = 0, direct = 0, cancels = 0, nativeStops = 0;
bool walking = false, hostReady = false;
Dictionary<string, Delegate> legacy = new();
void Bind(bool bridge, bool ariadne = false)
{
    var name = ariadne ? "Ariadne" : bridge ? "MappingTheRealm" : "vnavmesh";
    var mod = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(name), AssemblyBuilderAccess.Run).DefineDynamicModule(name);
    // Make a typed test delegate with the expected provider assembly identity.
    void Publish(string suffix, Delegate fn)
    {
        var sig = fn.GetType().GetMethod("Invoke")!;
        Type[] types = [fn.GetType(), .. sig.GetParameters().Select(p => p.ParameterType)];
        var stub = new DynamicMethod("Fixture", sig.ReturnType, types, mod);
        var il = stub.GetILGenerator();
        for (int i = 0; i < types.Length; i++) il.Emit(OpCodes.Ldarg, i);
        il.Emit(OpCodes.Callvirt, sig);
        il.Emit(OpCodes.Ret);
        var fixture = stub.CreateDelegate(fn.GetType(), fn);
        legacy[suffix] = fixture;
        Set(v + suffix, fixture, fn is Action ? "Action" : "Func");
    }
    Publish("Nav.IsReady", () => hostReady);
    Publish("Nav.BuildProgress", () => 1f);
    Publish(path, (Vector3 a, Vector3 b, bool f) => Task.FromResult<List<Vector3>>([new(1)]));
    Publish(path + "WithTolerance", (Vector3 a, Vector3 b, bool f, float r) => Task.FromResult<List<Vector3>>([new(1)]));
    Publish(path + "Cancelable", (Vector3 a, Vector3 b, bool f, CancellationToken t) => Task.FromResult<List<Vector3>>([new(1)]));
    Publish(start, (Vector3 a, bool f) => { nativeMoves++; return walking = true; });
    Publish(close, (Vector3 a, bool f, float d) => { nativeMoves++; return walking = true; });
    Publish(finding, () => false);
    Publish(running, () => walking);
    Publish(stop, () => { walking = false; nativeStops++; });
    if (!bridge) Publish(cancel, () => { cancels++; });
}
var current = new TaskCompletionSource();
int directStops = 0, areas = 0, released = 0;
ulong plan = 0;
Set(mtr + "IsReady", () => true);
Set(mtr + "GetMeshStatus", () => (11u, true, true, false, false, 1f));
Set(mtr + "IsMoving", () => false);
Set(mtr + "IsPathing", () => false);
Set(mtr + "IsPathfinding", () => false);
Set(mtr + "Stop", () => { directStops++; current.TrySetCanceled(); }, "Action");
Set(mtr + "MoveTo", (Vector3 a, bool f) => { direct++; return current.Task; });
Set(mtr + "CalculatePath", (Vector3 a, Vector3 b, bool f, CancellationToken token) => Task.FromResult<Vector3[]>([new(2)]));
Set(mtr + "PathToArea", (uint zone, Vector3 dest, float range, bool height, Options options) =>
{
    if (zone == 11 && dest == Vector3.One && height && range == 3 && options.StayInZone &&
        !options.UseAetherytes && !options.UseAethernet && !options.UseWarps && !options.UseChocoboPorter && options.UseFlight)
        areas++;
    return current.Task;
});
Set(nx + "Move.CurrentPlanID", () => plan);
Set(nx + "Move.To", (Vector3 dest, int mode, float t) => plan = 10);
Set(nx + "Nav.IsGroundReady", () => true);
Set(nx + "Nav.IsFlightReady", () => true);
Set(nx + "Nav.SessionEpoch", () => 1L);
Set(nx + "Plan.Create", (Vector3 a, Vector3 b, int mode, float range) => 5UL);
Set(nx + "Plan.GetInfo", (ulong id) => (id == 5 ? 2 : 3, 1, 1, 1, 0, (Vector3?)null, new List<Vector3> { new(3) }));
Set(nx + "Plan.Release", (ulong id) => { if (id == plan) { plan = 0; released++; } }, "Action");
Bind(false);
Tick();
Check(settings.Language == "en" && settings.Routes["OldPlugin"] == Engine.Navex &&
    settings.Movement["OldPlugin"] == "hybrid mount", "migration from the public 0.4 configuration");
Cmd("remove oldplugin");
Check(!settings.Routes.ContainsKey("oldplugin") && !settings.Movement.ContainsKey("oldplugin"), "public remove command");
Cmd("set Joe mtr");
Cmd("set Sue navex");
Check(Call<bool>("Nav.IsReady"), "MTR overrides unready native provider");
Check(Start() && direct == 1 && Call<bool>(finding), "direct MTR handles SimpleMove");
caller = "Sue";
Stop();
Check(directStops == 0 && !Start(), "another plugin cannot interrupt MTR");
caller = "Joe";
Cmd("set Joe vnavmesh");
Stop(); Tick();
Check(directStops == 1 && nativeStops == 0 && cancels == 0, "stop stays with selected engine");
Check(Start() && walking && nativeMoves == 1, "switch back to vnavmesh");
Stop(); Tick();
Check(!walking && nativeStops == 1 && cancels == 1, "native stop and cancel restored");
caller = "Sue";
Check(Start() && plan == 10 && Call<bool>(running), "Navex handles movement");
Stop(); Tick();
Check(released == 1 && plan == 0 && nativeStops == 1, "Navex released once");
Cmd("set Joe mtr");
caller = "Joe"; current = new();
Check(Call<bool>(close, Vector3.One, true, 3f) && areas == 1, "MTR local area options converted by Dalamud");
Stop(); Tick();
foreach (var (who, expected) in new[] { ("Joe", 2), ("Sue", 3), ("Jim", 1) })
{
    caller = who;
    var route = Call<Route>(path, Vector3.Zero, Vector3.One, false);
    Tick();
    Check(route.Result.Single().X == expected, "three way path: " + who);
}
Cmd("off");
Check(ReferenceEquals(Get(v + path), legacy[path]), "off restores original paths");
foreach (var (name, handler) in legacy) Set(v + name, null, handler is Action ? "Action" : "Func");
legacy.Clear();
loaded.RemoveAt(2);
Bind(true);
changed!.DynamicInvoke(Stub.Make<IActivePluginsChangedEventArgs>((m, a) => new[] { "vnavmesh" }));
Tick();
Cmd("mtr");
Cmd("set Sue navex");
Check(Get(v + cancel, "Action") != null, "bridge gains CancelAll");
foreach (var (who, expected) in new[] { ("Sue", 3), ("Jim", 1) })
{
    caller = who;
    var route = Call<Route>(path + "WithTolerance", Vector3.Zero, Vector3.One, false, 2f);
    Tick();
    Check(route.Result.Single().X == expected, "two way path without vnavmesh: " + who);
}
caller = "Jim";
Check(Start() && nativeMoves == 2 && walking, "native MTR bridge simple move");
Stop(); Tick();
Check(nativeStops == 2 && !walking && cancels == 1, "bridge maps CancelAll and Stop to one Stop");
caller = "Sue";
Check(Call<bool>("Nav.IsReady") && Start() && plan == 10, "Navex on MTR-only host");
Cmd("off");
Stop(); Tick();
Check(released == 2 && Get(v + cancel, "Action") == null && ReferenceEquals(Get(v + path), legacy[path]), "off waits until stop and removes only adapter channels");
Cmd("navex");
Set(v + "Nav.BuildProgress", null);
Tick();
Check(Get(v + path) == null && Get(v + cancel, "Action") == null, "bridge unbound without stale restoration");
// Simulate a delayed bridge after login, then vnavmesh taking over the same gates.
Bind(true);
Cmd("mtr");
Check(Get(v + cancel, "Action") != null && Start(), "delayed bridge attaches");
Stop(); Tick();
loaded.Add(Exposed("vnavmesh"));
Bind(false);
changed!.DynamicInvoke(Stub.Make<IActivePluginsChangedEventArgs>((m, a) => new[] { "vnavmesh" }));
Tick();
current = new();
Check(Start() && direct == 2 && !walking, "vnavmesh re-enabled while MTR remains selected");
Stop(); Tick();
Cmd("off");
Check(ReferenceEquals(Get(v + cancel, "Action"), legacy[cancel]), "leave newer vnavmesh cancellation intact");
// Simulate vnavmesh unloading while NavAdapter is still routing.
Cmd("set Sue navex");
foreach (var (name, handler) in legacy) Set(v + name, null, handler is Action ? "Action" : "Func");
legacy.Clear();
loaded.RemoveAt(2);
Bind(true);
changed!.DynamicInvoke(Stub.Make<IActivePluginsChangedEventArgs>((m, a) => new[] { "vnavmesh" }));
Tick();
caller = "Sue";
Check(Start() && plan == 10 && Get(v + cancel, "Action") != null, "active switch from vnavmesh to MTR bridge");
Stop(); Tick();
caller = "Jim";
Check(Start() && walking && direct == 2, "vnavmesh preference resolves to bridge after unload");
Stop(); Tick();
Cmd("off");
// Publish five distinct paths so any fallback is visible in the CSV.
loaded.Add(Exposed("vnavmesh"));
Bind(false);
loaded.Add(Exposed("NavReborn"));
loaded.Add(Exposed("Ariadne"));
const string nr = "NavReborn.", ar = "Ariadne.";
bool nrActive = false, arActive = false, teleport = false, preferFlight = false, volume = true;
int nrStops = 0, arStops = 0;
CancellationToken observed = default;
Set(nr + "Mesh.IsReady", () => true);
Set(nr + "Mesh.HasVolume", () => volume);
Set(nr + "Move.IsPathfinding", () => false);
Set(nr + "Move.IsFollowing", () => nrActive);
Set(nr + "Move.To", (Vector3 p, bool f) => nrActive = true);
Set(nr + "Move.ToInRange", (Vector3 p, bool f, float r) => nrActive = r == 3 && f);
Set(nr + "Move.Stop", () => { nrActive = false; nrStops++; }, "Action");
Set(nr + "Pathfind.ComputeCancelable", (Vector3 a, Vector3 b, bool f, CancellationToken t) =>
{
    observed = t;
    return Task.FromResult<List<Vector3>>([new(4)]);
});
Set(nr + "Pathfind.ComputeInRange", (Vector3 a, Vector3 b, bool f, float r) =>
    Task.FromResult<List<Vector3>>([new(4, r, 0)]));
Set(ar + "Nav.IsReady", () => true);
Set(ar + finding, () => false);
Set(ar + running, () => arActive);
Set(ar + "Path.IsSteering", () => false);
Set(ar + "SimpleMove.GetUseAetherytes", () => teleport);
Set(ar + "SimpleMove.GetPreferFlying", () => preferFlight);
Set(ar + start, (Vector3 p, bool f) => arActive = true);
Set(ar + close, (Vector3 p, bool f, float r) => arActive = r == 3 && f);
Set(ar + stop, () => { arActive = false; arStops++; }, "Action");
Set(ar + path, (Vector3 a, Vector3 b, bool f) => Task.FromResult<List<Vector3>>([new(5)]));
Set(ar + path + "WithTolerance", (Vector3 a, Vector3 b, bool f, float r) =>
    Task.FromResult<List<Vector3>>([new(5, r, 0)]));
void Reload(params string[] names)
{
    changed!.DynamicInvoke(Stub.Make<IActivePluginsChangedEventArgs>((m, a) => names));
    Tick();
}
Reload("vnavmesh", "NavReborn", "Ariadne");
Cmd("navex");
Cmd("set Joe nr");
Cmd("set Sue ariadne");
foreach (var (who, x) in new[] { ("Joe", 4), ("Sue", 5) })
{
    caller = who;
    var route = Call<Route>(path + "WithTolerance", Vector3.Zero, Vector3.One, false, 2f);
    Tick();
    Check(route.IsCompletedSuccessfully && route.Result.Single() == new Vector3(x, 2, 0), "range query " + who);
    Check(Call<bool>("Nav.IsReady") && Call<bool>(close, Vector3.One, true, 3f) &&
        Call<bool>(running) && nrActive == (x == 4) && arActive == (x == 5), "range movement " + who);
    caller = "Other";
    Stop();
    Check(!Start() && Call<bool>(running), "foreign stop and competing move blocked " + who);
    caller = who;
    Cmd("set " + who + " navex");
    Stop(); Tick();
    Check(!nrActive && !arActive && !Call<bool>(running) && nrStops + arStops == x - 3, "owner stop after switch " + who);
}
caller = "Joe";
Cmd("set Joe nr");
var pending = Call<Route>(path, Vector3.Zero, Vector3.One, false);
Call<object>(cancel);
Tick();
Check(observed.IsCancellationRequested && pending.IsCanceled, "NavReborn receives caller cancellation");
Cmd("set Joe ariadne");
using (var cts = new CancellationTokenSource())
{
    var waiting = Call<Route>(path + "Cancelable", Vector3.Zero, Vector3.One, false, cts.Token);
    cts.Cancel(); Tick();
    Check(waiting.IsCanceled, "Ariadne cancels local wait");
}
teleport = true;
Check(!Start() && !arActive && !walking, "refuse automatic teleport");
teleport = false;
preferFlight = true;
Check(!Start() && !arActive && !walking && guards == 2, "refuse automatic flight for ground");
preferFlight = false;
Check(Start() && arActive && Call<bool>(running), "Ariadne ground movement");
Stop(); Tick();
hostReady = true;
string[][] RunPaths(string args)
{
    var before = Directory.GetFiles(testDir.FullName, "*.csv", SearchOption.AllDirectories);
    Cmd("bench " + args);
    for (int i = 0; i < 45; i++) Tick();
    var output = Directory.GetFiles(testDir.FullName, "*.csv", SearchOption.AllDirectories).Except(before).Single();
    return File.ReadAllLines(output).Skip(1).Select(s => s.Split(',')).ToArray();
}
position = new(1.25f, 2, 3);
Cmd("bench mark");
position = Vector3.Zero;
var marked = RunPaths("ground mark 1");
Check(marked.Length == 10 && marked.All(s => s[3] == "0" && s[6] == "1.25" && s[7] == "2" && s[8] == "3"),
    "saved goal, current start, one measured round");
var samples = RunPaths("ground 0 0 0 3 3 3 5");
Check(samples.Length == 30 && samples.Count(row => row[10] == "0") == 5, "paths CSV and warmups");
foreach (var (name, x) in new[] { ("Vnavmesh", 1), ("Mtr", 2), ("Navex", 3), ("NavReborn", 4), ("Ariadne", 5) })
{
    var rows = samples.Where(s => s[9] == name).ToArray();
    Check(rows.Length == 6 && rows.All(s => Math.Abs(double.Parse(s[14], System.Globalization.CultureInfo.InvariantCulture) -
        Math.Sqrt(3) * x) < 0.001 && s[11] == (x == 3 ? "ok" : "short")), "unrouted samples " + name);
}
volume = false;
Check(RunPaths("flight 0 0 0 1 1 1 1").Where(s => s[9] == "NavReborn").All(s => s[11] == "not_ready"),
    "no volume does not fall back to ready vnavmesh");
volume = true;
current = new();
var trialEngines = new[] { "vnavmesh", "mtr", "navex", "nr", "ariadne" };
foreach (var name in trialEngines)
{
    position = Vector3.Zero;
    int mtrBefore = direct;
    Cmd("bench move " + name);
    Check(walking == (name == "vnavmesh") && (direct > mtrBefore) == (name == "mtr") &&
        (plan == 10) == (name == "navex") && nrActive == (name == "nr") && arActive == (name == "ariadne") &&
        !Start(), "exclusive benchmark movement " + name);
    position = Vector3.One;
    arActive = nrActive = walking = false;
    plan = 0;
    if (name == "mtr") current.SetResult();
    Tick(); Tick(); // Navex retains its stop handler for the rest of the completion frame.
}
var trials = Directory.GetFiles(testDir.FullName, "*-Move.csv", SearchOption.AllDirectories)
    .Select(p => File.ReadAllLines(p).Last().Split(',')).ToArray();
Check(trials.Length == 5 && trials.All(s => s[11] == "arrived") && trials.Select(s => s[9]).Distinct().Count() == 5
    && trials.Select(s => s[19]).Distinct().Count() == 1, "five independent arrivals for one course");
position = Vector3.Zero;
Cmd("bench move nr");
Cmd("bench stop"); Tick();
Check(!nrActive, "explicit stop frees the selected engine");
Cmd("bench move ariadne");
Cmd("off"); Tick();
Check(!arActive && ReferenceEquals(Get(v + path), legacy[path]), "off cancels benchmark before detaching");
void ClearLegacy()
{
    foreach (var (name, handler) in legacy) Set(v + name, null, handler is Action ? "Action" : "Func");
    legacy.Clear();
}
ClearLegacy();
loaded.RemoveAt(2);
Bind(true);
Reload("vnavmesh");
Cmd("navreborn");
Check(Start() && nrActive && !walking, "NavReborn with only MTR hosting");
Stop(); Tick();
Cmd("ariadne");
Check(Start() && arActive && !walking, "Ariadne with only MTR hosting");
Stop(); Tick();
Check(RunPaths("ground 0 0 0 1 1 1 1").Count(s => s[9] == "Vnavmesh" && s[11] == "missing") == 2,
    "MTR bridge never counted as vnavmesh");
Cmd("off");
ClearLegacy();
// Simulate an installed MTR with legacy compatibility disabled. The opt-in
// Navex mode should retain all 26 gates without losing direct routing.
foreach (var suffix in new[] { "Nav.IsReady", "Nav.GroundProgress", "Nav.FlightProgress", "Nav.Reload",
    "Nav.Rebuild", "Query.Ground.NearestPoint", "Query.Ground.IsConnected", "Query.ResolveFlag", "Plan.Cancel" })
    Set(nx + suffix, () => true);
Set(nx + "Move.SetPaused", (bool _) => { }, "Action");
Cmd("standalone on");
var readStatus = (Func<object>)Get("NavAdapter.MCP.Status")!;
var summary = (Dictionary<string, object>)readStatus();
Check(summary["gates"].Equals(26) && summary["mode"].Equals("standalone"), "MTR direct with 26 Navex gates");
foreach (var (backend, sentinel) in new[] { ("mtr", 2), ("navex", 3), ("nr", 4), ("ariadne", 5) })
{
    Cmd("set Joe " + backend);
    var result = Call<Route>(path, Vector3.Zero, Vector3.One, false);
    Tick();
    Check(result.IsCompletedSuccessfully && result.Result.Single().X == sentinel, "26 gates routing " + backend);
}
Check(Start() && arActive && Call<bool>(running), "Ariadne movement on Navex gates");
Stop(); Tick();
Check(!arActive && !Call<bool>(running), "stop forwarded on Navex gates");
Cmd("off");
loaded.RemoveAt(1);
Reload("MappingTheRealm");
Cmd("nr");
Check(Start() && nrActive, "standalone without vnavmesh and MTR");
Stop(); Tick();
Cmd("off");
Check(Get(v + path) == null && Get(v + stop, "Action") == null, "standalone cleanup");
Bind(false, true);
Reload("Ariadne");
Cmd("nr");
Check(Start() && nrActive, "route through Ariadne compatibility host");
Stop(); Tick();
Cmd("off");
Check(ReferenceEquals(Get(v + path), legacy[path]), "Ariadne restoration");
testDir.Delete(true);
Console.WriteLine(checks + " integration checks passed");
class Options
{
    public bool StayInZone { get; set; }
    public bool UseFlight { get; set; }
    public bool UseAetherytes { get; set; } = true;
    public bool UseAethernet { get; set; } = true;
    public bool UseWarps { get; set; } = true;
    public bool UseChocoboPorter { get; set; } = true;
}
