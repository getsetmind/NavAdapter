using NavAdapter;
using System.Reflection;
using System.Numerics;

int passed = 0;
void Check(bool ok, string test)
{
    if (!ok) throw new Exception(test);
    Console.WriteLine($"PASS {test}");
    passed++;
}

Check(new Localization(null).Index == 0 && new Localization("invalid").Index == 0, "default to Japanese");
Check(new Localization("en").Text("振り分け") == "Routing", "English navigation");
Check(new Localization("zh").Text("診断") == "诊断", "Chinese navigation");
foreach (var code in Localization.Codes)
{
    var loc = new Localization(code);
    Check(loc.Modes.Length == Enum.GetValues<Travel>().Length && loc.Choices.Length == 6
        && loc.Text("Navex") == "Navex", $"stable choices in {code}");
    Check(Localization.Translations.Keys.All(k =>
        !string.IsNullOrWhiteSpace(loc.Text(k)) &&
        System.Text.CompositeFormat.Parse(k).MinimumArgumentCount ==
        System.Text.CompositeFormat.Parse(loc.Text(k)).MinimumArgumentCount), $"valid translated formats in {code}");
}

long frame = 0;
int readyReads = 0;
bool readFailure = false;
var flag = new FrameFlag(() => frame, () =>
{
    readyReads++;
    if (readFailure) throw new InvalidOperationException();
    return frame > 0;
});
Check(!flag.Get() && !flag.Get() && readyReads == 1, "share negative readiness in one update");
frame++;
Check(flag.Get() && flag.Get() && flag.Get() && readyReads == 2, "refresh and share positive readiness");
frame++;
readFailure = true;
try { flag.Get(); } catch (InvalidOperationException) { }
readFailure = false;
Check(flag.Get() && readyReads == 4, "retry after readiness error in same update");
Check(!new FrameFlag(() => frame, () => false).Get(), "recreated transport starts cold");

var usage = new CallerUsage();
Check(new[] { "vnavmesh", "VNAVMESH", "NavEx", "navadapter" }.All(n =>
    !CallerUsage.IsCaller(n) && !usage.Record(n, IpcUsage.SimpleMove)), "exclude engines and adapter from callers");
Check(usage["Example"] == IpcUsage.Unknown && !usage.CanConfigureMove("Example", true), "unknown caller");
Check(!usage.Record(null, IpcUsage.SimpleMove) && !usage.Record(" ", IpcUsage.Pathfind) && !usage.Names.Any(), "ignore anonymous requests");
Check(usage.Record("Example", IpcUsage.Pathfind) && !usage.CanConfigureMove("Example", true), "path-only caller");
Check(!usage.Record("EXAMPLE", IpcUsage.Pathfind) && usage.Names.Count() == 1, "deduplicate caller");
Check(usage.Record("example", IpcUsage.SimpleMove) && usage.CanConfigureMove("Example", true)
    && usage["Example"] == (IpcUsage.Pathfind | IpcUsage.SimpleMove), "path then movement");
Check(!usage.CanConfigureMove("Example", false), "native disables move options");
Check(usage.Record("Lifestream", IpcUsage.SimpleMove) && usage.CanConfigureMove("Lifestream", true), "no special cases by name");
Check(usage.Record("Lifestream", IpcUsage.Pathfind) && usage.CanConfigureMove("Lifestream", true), "movement then path");
usage.Forget("EXAMPLE");
Check(usage["Example"] == IpcUsage.Unknown && usage.Names.Single() == "Lifestream", "forget only selected caller");
Check(usage.Record("Example", IpcUsage.Pathfind) && !usage.CanConfigureMove("Example", true), "redetect without old movement history");
Check(usage.Record("Explicit", IpcUsage.Waypoints) && !usage.CanConfigureMove("Explicit", true),
    "Path.MoveTo does not enable SimpleMove options");

var channel = new FakeChannel();
Func<int> orig = () => 5;
channel.Func = orig;
var provider = new Provider(channel);
var slot = new Slot<Func<int>>(provider, f => channel.Func = f, f => () => f() + 1, f => f == orig);
slot.Refresh();
slot.Refresh();
Check(slot.Active && ((Func<int>)channel.Func!)() == 6, "no recursion after repeated refresh");
slot.Dispose();
Check(ReferenceEquals(channel.Func, orig), "restore original");
slot.Refresh();
channel.Func = null;
slot.Dispose();
Check(channel.Func == null, "do not revive unloaded provider");
channel.Func = new Func<int>(() => 7);
slot.Refresh();
Check(!slot.Active, "ignore foreign provider");
channel.Func = orig;
slot.Refresh();
channel.Func = new Func<int>(() => 9);
slot.Dispose();
Check(((Func<int>)channel.Func)() == 9, "do not replace newer handler");

var owned = new PublishedSlot<Func<int>>(provider, f => channel.Func = f, () => channel.Func = null, orig);
bool conflict = false;
try { owned.Publish(); } catch (InvalidOperationException) { conflict = true; }
owned.Dispose();
Check(conflict && ((Func<int>)channel.Func!)() == 9, "standalone refuses occupied provider");
channel.Func = null;
owned.Publish();
Check(ReferenceEquals(channel.Func, orig), "standalone fills empty provider");
owned.Dispose();
owned.Dispose();
Check(channel.Func == null, "standalone detaches idempotently");
owned.Publish();
channel.Func = new Func<int>(() => 13);
owned.Dispose();
Check(((Func<int>)channel.Func!)() == 13, "standalone preserves new provider on cleanup");
channel.Func = null;
var failing = new PublishedSlot<Func<int>>(provider, f =>
{
    channel.Func = f;
    throw new InvalidOperationException();
}, () => channel.Func = null, orig);
try { failing.Publish(); } catch (InvalidOperationException) { }
failing.Dispose();
Check(channel.Func == null, "rollback after registration throws");
var geometry = new Geometry((p, e) => e.Y == 2048 ? new(0, 4, 0) : new(0, 0, 0),
    (start, p) => p.Y == 0, () => Vector3.Zero);
Check(geometry.Nearest(Vector3.One, 5, 2048, false) == new Vector3(0,4,0)
    && geometry.Nearest(Vector3.One, 5, 2048, true) == null, "nearest and reachable use separate filters");
Check(geometry.Floor(Vector3.One, false, 4) == Vector3.Zero, "floor skips ceiling");
Check(geometry.Floor(-Vector3.One, true, 4) == null && geometry.Floor(Vector3.One, true, .25f) == null,
    "floor never above or outside search area");
var noPlayer = new Geometry((p, e) => Vector3.Zero, (_, _) => true, () => null);
Check(noPlayer.Floor(Vector3.One, true, 1) == Vector3.Zero && noPlayer.Floor(Vector3.One, false, 1) == null,
    "reachable floor needs a player");
Check(geometry.Floor(new(float.NaN), true, 4) == null && geometry.Nearest(Vector3.Zero, 1, -1, false) == null,
    "bad geometry rejected");

var plans = new FakePlans();
var planner = new Planner(plans, _ => {});
var req = new Request(Vector3.Zero, Vector3.One, false, 0);
int calls = 0;
Task<List<Vector3>> Original()
{
    calls++;
    return Task.FromResult<List<Vector3>>([Vector3.Zero]);
}

var first = planner.Start(req, default, Original);
planner.Tick();
Check(!first.IsCompleted && planner.Count == 1, "pending");
plans.Next = new(2,1,[Vector3.One]);
planner.Tick();
Check((await first).Single() == Vector3.One && calls == 0 && plans.Released == 1, "complete");
Check(planner.LastElapsedMs >= 0 && planner.LastFallback == null, "route diagnostics record successful latency");
foreach (var response in new Result[] { new(8,3,[Vector3.One]), new(2,1,[]), new(2,2,[new(float.NaN)]) })
{
    plans.Next = response;
    var fallback = planner.Start(req, default, Original);
    planner.Tick();
    Check((await fallback).Single() == Vector3.Zero, "reject partial, empty or nonfinite path");
}
using var cancel = new CancellationTokenSource();
Check(planner.LastFallback != null && planner.Fallbacks == 3, "invalid routes have diagnostic reasons");
var canceled = planner.Start(req, cancel.Token, Original);
cancel.Cancel();
planner.Tick();
Check(canceled.IsCanceled && plans.Canceled == 1 && plans.Released == 5 && calls == 3, "cancel and release");
var stale = planner.Start(req, default, Original);
plans.Epoch++;
planner.Tick();
Check(stale.IsCanceled && plans.Released == 5 && calls == 3, "never release stale ID");
plans.Available = false;
Check((await planner.Start(req, default, Original)).Single() == Vector3.Zero && calls == 4, "not ready");
Check(planner.LastFallback == "地図の準備中", "unavailable route reason");
plans.Available = true;
var pending = planner.Start(req, default, Original);
planner.Reset(false);
Check(pending.IsCanceled && planner.Count == 0 && plans.Released == 5, "reload");
var single = new FakePlans { Available = false };
var only = new Planner(single, _ => {});
Check(only.Start(req, default, null).IsFaulted && only.Failures == 1 && only.Fallbacks == 0,
    "standalone missing map faults without fallback");
single.Available = true;
Check(only.Start(req with { Range = -1 }, default, null).IsFaulted && only.Count == 0,
    "standalone rejects negative query tolerance");
single.Next = new(8,3,[Vector3.One]);
var partial = only.Start(req, default, null);
only.Tick();
Check(partial.IsFaulted && only.Fallbacks == 0 && single.Released == 1, "standalone never reports partial success");
single.Next = new(2,2,[Vector3.One]);
var exact = only.Start(req, default, null);
only.Tick();
Check((await exact).Single() == Vector3.One && only.Successes == 1, "standalone path accepted");
var c1 = only.Start(req, default, null);
var c2 = only.Start(req, default, null);
Check(only.Count == 2, "standalone concurrent queries");
only.Reset(true);
Check(c1.IsCanceled && c2.IsCanceled && single.Canceled == 2 && single.Released == 4 && only.Count == 0,
    "standalone cancel all releases all pending queries");
MovementTests.Run(Check);
if (Environment.GetEnvironmentVariable("DALAMUD_HOME") is string dir)
{
    var dll = Assembly.LoadFrom(Path.GetFullPath(Path.Combine(dir, "Dalamud.dll")));
    const string ns = "Dalamud.Plugin.Ipc.Internal.";
    var type = dll.GetType(ns + "CallGatePubSubBase", true)!;
    var prop = type.GetProperty("Channel", BindingFlags.NonPublic | BindingFlags.Instance)!;
    var func = prop.PropertyType.GetProperty("Func")!;
    Check(func.PropertyType == typeof(Delegate), $"Dalamud {dll.GetName().Version} channel shape");
    var real = Activator.CreateInstance(prop.PropertyType, "NavAdapter.Tests")!;
    func.SetValue(real, orig);
    // Supply an isolated channel without starting Dalamud's game service container.
    var gateType = dll.GetType(ns + "CallGatePubSub`1", true)!.MakeGenericType(typeof(int));
    var gate = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(gateType);
    prop.SetValue(gate, real);
    var register = gateType.GetMethod("RegisterFunc", BindingFlags.Public | BindingFlags.Instance)!;
    var realSlot = new Slot<Func<int>>(gate, f => register.Invoke(gate, [f]),
        f => () => f() + 10, f => f == orig);
    var invoke = prop.PropertyType.GetMethod("InvokeFunc", BindingFlags.NonPublic | BindingFlags.Instance)!
        .MakeGenericMethod(typeof(int));
    int Read() => (int)invoke.Invoke(real, [Array.Empty<object>()])!;
    realSlot.Refresh();
    Check(Read() == 15, "Dalamud InvokeFunc uses current handler");
    realSlot.Dispose();
    Check(Read() == 5, "Dalamud InvokeFunc restores handler");

    var registerStop = gateType.GetMethod("RegisterAction", BindingFlags.Public | BindingFlags.Instance)!;
    var invokeStop = prop.PropertyType.GetMethod("InvokeAction", BindingFlags.NonPublic | BindingFlags.Instance)!;
    int stops = 0;
    Action stop = () => stops++;
    void Register(Action f) => registerStop.Invoke(gate, [f]);
    Register(stop);
    var stopSlot = new Slot<Action>(gate, Register, _ => () => stops += 10, f => f == stop);
    stopSlot.Refresh();
    invokeStop.Invoke(real, [Array.Empty<object>()]);
    Check(stops == 10 && Read() == 5, "Dalamud action slot independent of Func");
    stopSlot.Dispose();
    invokeStop.Invoke(real, [Array.Empty<object>()]);
    Check(stops == 11, "Dalamud restores original stop action");

    var unregister = gateType.GetMethod("UnregisterFunc", BindingFlags.Public | BindingFlags.Instance)!;
    var unregisterStop = gateType.GetMethod("UnregisterAction", BindingFlags.Public | BindingFlags.Instance)!;
    var action = prop.PropertyType.GetProperty("Action")!;
    unregister.Invoke(gate,null);
    unregisterStop.Invoke(gate,null);
    var fresh = new PublishedSlot<Func<int>>(gate, f => register.Invoke(gate,[f]),
        () => unregister.Invoke(gate,null), () => 42);
    var freshStop = new PublishedSlot<Action>(gate, Register,
        () => unregisterStop.Invoke(gate,null), () => stops += 20);
    fresh.Publish();
    freshStop.Publish();
    invokeStop.Invoke(real,[Array.Empty<object>()]);
    Check(Read() == 42 && stops == 31, "Dalamud registers standalone function and action");
    fresh.Dispose();
    freshStop.Dispose();
    Check(func.GetValue(real) == null && action.GetValue(real) == null, "Dalamud clears standalone candidates");
    fresh.Publish();
    freshStop.Publish();
    register.Invoke(gate,[orig]);
    Register(stop);
    fresh.Dispose();
    freshStop.Dispose();
    invokeStop.Invoke(real,[Array.Empty<object>()]);
    Check(Read() == 5 && stops == 32, "Dalamud native provider returns without being removed");
}
RoutingTests.Run(Check);
BenchmarkTests.Run(Check);
Console.WriteLine($"{passed} passed");
class FakeChannel { public Delegate? Func { get; set; } }
class ProviderBase(object channel) { protected object Channel { get; } = channel; }
sealed class Provider(object channel) : ProviderBase(channel);
sealed class FakePlans : IPlans
{
    public long Epoch { get; set; } = 1;
    public bool Available = true;
    public bool Ready(bool fly) => Available;
    public Result Next = new(1,-1,[]);
    public int Canceled, Released;
    public ulong Create(Request request) => 1;
    public Result Read(ulong id) => Next;
    public void Cancel(ulong id) => Canceled++;
    public void Release(ulong id) => Released++;
}
