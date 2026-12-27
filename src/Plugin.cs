using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Dalamud.Configuration;
using Dalamud.Game.Command;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Route = System.Threading.Tasks.Task<System.Collections.Generic.List<System.Numerics.Vector3>>;

namespace NavAdapter;

public sealed class Settings : Routing, IPluginConfiguration { }

public sealed partial class Plugin : IDalamudPlugin, IBenchHost
{
    private const string Command = "/navadapter";
    private const string Help = "/navadapter [ui | diagnostics | settings | lang <ja|en|zh> | status | standalone <on|off> | vnavmesh | navex | mtr | navreborn | ariadne | set <InternalName> <engine|default> [auto|ground|flight|hybrid] [mount] | remove <InternalName> | bench | off]";
    private readonly IDalamudPluginInterface pi;
    private readonly IFramework framework;
    private readonly ICommandManager commands;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly Settings config;
    private readonly List<ISlot> slots = [];
    private readonly IMount mount;
    private readonly IClientState client;
    private Planner planner;
    private NavexPlans transport;
    private SimpleMove moves;
    private IMtr mtr;
    private MtrQueries queries;
    private readonly Dictionary<Engine, IDirect> engines = [];
    private readonly DirectQueries direct;
    private bool minimal;
    private const int RebornChanged = 8, AriadneChanged = 16;
    private ICallGateSubscriber<float>? bridgeMarker;
    private MovementRouter? router;
    private Backends backends;
    private const int NavexChanged = 1, VnavChanged = 2, MtrChanged = 4;
    private int changed = NavexChanged | VnavChanged | MtrChanged | RebornChanged | AriadneChanged;
    private bool CanRoute => framework.IsInFrameworkUpdateThread && enabled && Volatile.Read(ref changed) == 0;
    private bool enabled, standalone, attachFailed;
    private readonly PublishedSlot<Func<object>> statusSlot;
    private readonly CallerUsage usage = new();
    private readonly FrameFlag inWorld;
    private bool Requested => !config.Disabled && (standalone ? config.Standalone :
        config.Needed(backends.Bridge) || (!backends.Vnavmesh && (config.Standalone || backends.Ariadne || backends.Mtr)));
    private int Pending => planner.Count + direct.Count + queries.Count;
    private long nextCheck;
    private string last = "-";

    public Plugin(IDalamudPluginInterface pi, IFramework framework, ICommandManager commands,
        IChatGui chat, IPluginLog log, ICondition condition, IObjectTable objects, IClientState client)
    {
        this.pi = pi;
        this.framework = framework;
        this.commands = commands;
        this.chat = chat;
        this.log = log;
        config = pi.GetPluginConfig() as Settings ?? new();
        locale = new(config.Language);
        if (config.Migrate()) SaveSettings();
        inWorld = new(FrameStamp, () => !condition[ConditionFlag.BetweenAreas] &&
            !condition[ConditionFlag.BetweenAreas51] && objects.LocalPlayer != null);
        this.client = client;
        this.objects = objects;
        direct = new(Warn);
        bench = new(this, Clock, Report, Warn);
        mount = new GameMount(condition, objects);
        Connect();
        if (!commands.AddHandler(Command, new CommandInfo(OnCommand) { HelpMessage = Help }))
            throw new InvalidOperationException("Command already registered");
        var status = pi.GetIpcProvider<object>("NavAdapter.MCP.Status");
        statusSlot = new(status, status.RegisterFunc, status.UnregisterFunc, ReadStatus);
        try { statusSlot.Publish(); }
        catch (Exception ex) { log.Warning(ex, "NavAdapter.MCP.Status unavailable"); }
        pi.ActivePluginsChanged += Changed;
        framework.Update += Update;
        pi.UiBuilder.Draw += Draw;
        pi.UiBuilder.OpenMainUi += OpenSettings;
        pi.UiBuilder.OpenConfigUi += OpenPreferences;
    }

    private long FrameStamp() => framework.LastUpdateUTC.Ticks;

    // Dalamud may purge empty IPC channels while a provider is unloaded.
    // Reacquire all subscribers after changes instead of keeping stale channel references.
    [MemberNotNull(nameof(transport), nameof(planner), nameof(moves), nameof(mtr), nameof(queries))]
    private void Connect()
    {
        transport = new NavexPlans(pi, FrameStamp);
        planner = new(transport, Warn);
        moves = new(transport, Warn, mount, () => Environment.TickCount64, FrameStamp);
        mtr = backends.Mtr ? new MtrIpc(pi, client) : InactiveMtr.Instance;
        queries = new(mtr, Warn);
        engines.Clear();
        if (backends.NavReborn) engines[Engine.NavReborn] = new DirectIpc(pi, Engine.NavReborn);
        if (backends.Ariadne) engines[Engine.Ariadne] = new DirectIpc(pi, Engine.Ariadne);
    }

    private void Warn(Exception ex) => log.Warning(ex, "NavAdapter IPC failure");

    private void Changed(IActivePluginsChangedEventArgs args)
    {
        foreach (var name in args.AffectedInternalNames)
        {
            int flag = name.ToLowerInvariant() switch
            {
                "navex" => NavexChanged,
                "vnavmesh" => VnavChanged,
                "mappingtherealm" => MtrChanged,
                "navreborn" => RebornChanged,
                "ariadne" => AriadneChanged,
                _ => 0
            };
            if (flag != 0) Interlocked.Or(ref changed, flag);
        }
    }

    private bool Loaded(string name) => pi.InstalledPlugins.Any(p => p.IsLoaded &&
        string.Equals(p.InternalName, name, StringComparison.OrdinalIgnoreCase));

    private void Update(IFramework _)
    {
        int changes = Interlocked.Exchange(ref changed, 0);
        long now = Environment.TickCount64;
        // MTR can bind at login or undo its bridge without an ActivePluginsChanged event.
        // BuildProgress is never wrapped and disappears when that bridge unbinds.
        bool bridgeGone = bridgeMarker is { HasFunction: false };
        bool lost = enabled && (now >= nextCheck || bench.Active) && slots.Exists(slot => !slot.Active);
        if (changes != 0 || bridgeGone || lost)
        {
            Reset(changes, bridgeGone);
            backends = new(Loaded("vnavmesh"), Loaded("MappingTheRealm"), Loaded("Navex"),
                Loaded("NavReborn"), Loaded("Ariadne"));
            if (changes != 0) Connect();
            nextCheck = 0;
        }
        if (bench.Active && (bench.Kind is BenchKind.Move or BenchKind.Paths) && !inWorld.Get())
            bench.Cancel("zone_transition");
        if ((standalone || minimal) && (Pending > 0 || router?.RetainHandlers == true) && !inWorld.Get())
        {
            Interlocked.Increment(ref queryGeneration);
            planner.Reset(true);
            queries.Reset();
            direct.Cancel(null, true);
            router?.Reset(true);
            moves.Reset(true);
        }
        else
        {
            planner.Tick();
            queries.Tick();
            direct.Tick();
            moves.Tick();
            router?.Tick();
        }
        if (windowOpen && now >= nextRefresh) RefreshPanel();
        bench.Tick();
        if (Interlocked.Exchange(ref benchRequest, null) is { } request) BenchmarkCommand(request);
        if (enabled && (!Requested || SwitchStandalone) && !InUse) Detach(bridgeMarker is not { HasFunction: false });
        if (now >= nextCheck)
        {
            nextCheck = now + 1000;
            if (!enabled) Attach();
        }
    }

    private bool InUse => bench.Active || router?.RetainHandlers == true || planner.Count != 0 || queries.Count != 0 || direct.Count != 0;

    private bool WantsExtendedGates => config.Standalone && backends.Navex && !backends.Vnavmesh && !backends.Bridge;
    private bool SwitchStandalone => (standalone || minimal) && standalone != WantsExtendedGates;

    private void Attach(bool forBench = false)
    {
        if (enabled || (!Requested && !forBench)) return;
        if (!backends.Vnavmesh && !backends.Mtr && !backends.Ariadne && !backends.NavReborn &&
            (!config.Standalone || !backends.Navex)) return;
        try
        {
            var ready = pi.GetIpcProvider<bool>("vnavmesh.Nav.IsReady");
            string? owner = Slot<Func<bool>>.Owner(ready);
            // In the absence of vnavmesh both MTR and Ariadne can offer the same names.
            // Respect the actual owner. Never count Ariadne as vnavmesh in a benchmark.
            backends = backends with
            {
                AriadneHost = !backends.Vnavmesh && backends.Ariadne && owner == "Ariadne",
                // Respect an existing MTR bridge. Otherwise the user may have
                // opted into the full 26 Navex gates with MTR as a direct engine.
                MtrHost = owner != null || !config.Standalone || !backends.Navex
            };
            if (WantsExtendedGates)
            {
                AttachStandalone();
                router = new(moves, mtr, () => transport.Current != 0, () => false, () => false, () => { }, Warn, engines);
                minimal = false;
                standalone = enabled = true;
                attachFailed = false;
                return;
            }
            minimal = !backends.Bridge && !backends.Vnavmesh;
            if (minimal && (owner != null || (!backends.NavReborn && !backends.Ariadne) ||
                (!forBench && config.DefaultEngine is not (Engine.NavReborn or Engine.Ariadne)
                    && !config.Routes.Values.Any(e => e is Engine.NavReborn or Engine.Ariadne)))) return;
            if (backends.Bridge)
            {
                var marker = pi.GetIpcSubscriber<float>("vnavmesh.Nav.BuildProgress");
                if (!marker.HasFunction) return;
                bridgeMarker = marker;
            }
            Add<Func<bool>>(ready, ready.RegisterFunc, ready.UnregisterFunc, orig =>
            {
                hostReady = orig;
                return () =>
                {
                    if (!CanRoute) return orig();
                    var choice = Choose(ready, out _, false);
                    try
                    {
                        if (choice == Engine.Navex && (transport.Ready(false) || transport.Ready(true))) return true;
                        if (choice == Engine.Mtr && backends.Native != Engine.Mtr && mtr.Ready(null)) return true;
                        if (engines.TryGetValue(choice, out var directEngine) && directEngine.Ready(null)) return true;
                    }
                    catch (Exception ex) { Warn(ex); }
                    return orig();
                };
            }, minimal ? () => false : null);
            var basic = pi.GetIpcProvider<Vector3, Vector3, bool, Route>("vnavmesh.Nav.Pathfind");
            Add<Func<Vector3, Vector3, bool, Route>>(basic, basic.RegisterFunc, basic.UnregisterFunc,
                orig => (a, b, f) => Query(basic, new(a, b, f, 0), default, () => orig(a, b, f)),
                minimal ? (_, _, _) => Task.FromResult<List<Vector3>>([]) : null);
            var range = pi.GetIpcProvider<Vector3, Vector3, bool, float, Route>("vnavmesh.Nav.PathfindWithTolerance");
            Add<Func<Vector3, Vector3, bool, float, Route>>(range, range.RegisterFunc, range.UnregisterFunc,
                orig => (a, b, f, r) => Query(range, new(a, b, f, r), default, () => orig(a, b, f, r)),
                minimal ? (_, _, _, _) => Task.FromResult<List<Vector3>>([]) : null);
            var ct = pi.GetIpcProvider<Vector3, Vector3, bool, CancellationToken, Route>("vnavmesh.Nav.PathfindCancelable");
            Add<Func<Vector3, Vector3, bool, CancellationToken, Route>>(ct, ct.RegisterFunc, ct.UnregisterFunc,
                orig =>
                {
                    hostQuery = orig;
                    return (a, b, f, t) => Query(ct, new(a, b, f, 0), t, () => orig(a, b, f, t));
                }, minimal ? (_, _, _, t) => t.IsCancellationRequested ? Task.FromCanceled<List<Vector3>>(t)
                    : Task.FromResult<List<Vector3>>([]) : null);
            AttachMovement();
            enabled = true;
            attachFailed = false;
        }
        catch (Exception ex)
        {
            Detach(true);
            if (!attachFailed) log.Warning(ex, "Waiting for consistent vnavmesh, MTR or Ariadne IPC ownership. Check other bridges.");
            attachFailed = true;
        }
    }

    private void Add<T>(object provider, Action<T> register, Action unregister, Func<T, T> wrap, T? missing = null)
        where T : Delegate
    {
        string expected = backends.AriadneHost ? "Ariadne" : backends.Bridge ? "MappingTheRealm" : "vnavmesh";
        var slot = new Slot<T>(provider, register, wrap, d =>
            !minimal && d.GetInvocationList().Length == 1 &&
            d.Method.DeclaringType?.Namespace?.StartsWith("NavexBridge", StringComparison.Ordinal) != true &&
            string.Equals(d.Method.Module.Assembly.GetName().Name, expected, StringComparison.OrdinalIgnoreCase),
            unregister, missing);
        slots.Add(slot);
        slot.Refresh();
        if (!slot.Active) throw new InvalidOperationException($"Unexpected handler for {typeof(T)}");
    }

    private void AttachMovement()
    {
        Func<bool>? finding = null, running = null;
        Action? nativeStop = null;
        var progress = pi.GetIpcProvider<bool>("vnavmesh.SimpleMove.PathfindInProgress");
        Add<Func<bool>>(progress, progress.RegisterFunc, progress.UnregisterFunc, original =>
        {
            finding = original;
            return () => CanRoute ? router!.Observe(true) : original();
        }, minimal ? () => false : null);
        var active = pi.GetIpcProvider<bool>("vnavmesh.Path.IsRunning");
        Add<Func<bool>>(active, active.RegisterFunc, active.UnregisterFunc, original =>
        {
            running = original;
            return () => CanRoute ? router!.Observe(false) : original();
        }, minimal ? () => false : null);

        bool Start(ICallGateProvider source, Vector3 dest, bool fly, float tolerance, Func<bool> original)
        {
            if (bench.Active && bench.Kind == BenchKind.Move) return false;
            if (!CanRoute) return router?.RetainHandlers == true ? false : original();
            if (bench.Active && bench.Kind == BenchKind.Paths) bench.Cancel("external_move");
            var engine = Choose(source, out var name);
            if (usage.Record(name, IpcUsage.SimpleMove)) rowsDirty = true;
            return router!.Start(backends, engine, name, dest, fly, tolerance, config.Options(name), original);
        }
        var to = pi.GetIpcProvider<Vector3, bool, bool>("vnavmesh.SimpleMove.PathfindAndMoveTo");
        Add<Func<Vector3, bool, bool>>(to, to.RegisterFunc, to.UnregisterFunc, orig =>
        {
            hostMove = orig;
            return (dest, fly) => Start(to, dest, fly, 0, () => orig(dest, fly));
        }, minimal ? (_, _) => false : null);
        var close = pi.GetIpcProvider<Vector3, bool, float, bool>("vnavmesh.SimpleMove.PathfindAndMoveCloseTo");
        Add<Func<Vector3, bool, float, bool>>(close, close.RegisterFunc, close.UnregisterFunc, orig =>
            (dest, fly, range) => Start(close, dest, fly, range, () => orig(dest, fly, range)),
            minimal ? (_, _, _) => false : null);

        void Stop(ICallGateProvider provider, Action original, bool cancelQuery = false)
        {
            if (bench.Active && bench.Kind == BenchKind.Move) return;
            if (CanRoute)
            {
                var caller = provider.GetContext()?.SourcePlugin?.InternalName;
                if (cancelQuery && direct.Count > 0)
                {
                    direct.Cancel(caller);
                    if (!router!.RetainHandlers && !router.NativeBusy) return;
                }
                router!.Stop(caller, original);
            }
            else if (router?.RetainHandlers != true) original();
        }
        var stop = pi.GetIpcProvider<object>("vnavmesh.Path.Stop");
        Add<Action>(stop, stop.RegisterAction, stop.UnregisterAction, original =>
        {
            nativeStop = hostStop = original;
            return () => Stop(stop, original);
        }, minimal ? NoOp : null);
        var cancel = pi.GetIpcProvider<object>("vnavmesh.Nav.PathfindCancelAll");
        // MTR has no CancelAll. Only supply it while the bridge is active; an
        // unowned call must never stop an unrelated MTR travel route.
        Add<Action>(cancel, cancel.RegisterAction, cancel.UnregisterAction,
            original =>
            {
                hostCancel = original;
                return () => Stop(cancel, original, true);
            }, backends.Bridge || minimal ? NoOp : null);
        router = new(moves, mtr, () => transport.Current != 0, finding!, running!, nativeStop!, Warn, engines);
        static void NoOp() { }
    }

    private Engine Choose(ICallGateProvider provider, out string? name, bool record = true)
    {
        name = provider.GetContext()?.SourcePlugin?.InternalName;
        var request = config.Select(name);
        var selected = backends.Resolve(request);
        if (record) last = $"{name ?? "?"} -> {selected}" + (request == selected ? "" : $" ({request} unavailable)");
        return selected;
    }

    private Route Query(ICallGateProvider provider, Request request, CancellationToken token, Func<Route> original)
    {
        if (!CanRoute) return original();
        if (bench.Active && bench.Kind == BenchKind.Paths) bench.Cancel("external_query");
        var engine = Choose(provider, out var caller);
        if (usage.Record(caller, IpcUsage.Pathfind)) rowsDirty = true;
        if (engine == backends.Native && !backends.AriadneHost) return original();
        return engine switch
        {
            Engine.Navex => planner.Start(request, token, original),
            Engine.Mtr => queries.Start(request, token, original),
            Engine.NavReborn or Engine.Ariadne => direct.Start(engines[engine], caller, request, token, original),
            _ => original()
        };
    }

    private void OnCommand(string _, string args)
    {
        var words = args.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        switch (words)
        {
            case []: windowOpen = !windowOpen; nextRefresh = 0; return;
            case ["ui"]: OpenSettings(); return;
            case ["bench", "ui"]: OpenSettings(); page = Page.Benchmark; return;
            case ["diagnostics"]: OpenSettings(); page = Page.Diagnostics; return;
            case ["settings"]: OpenPreferences(); return;
            case ["lang", var code] when Localization.Codes.Contains(code):
                SetLanguage(code);
                chat.Print(T(saveFailed ? "設定を保存できませんでした。" : "表示言語を変更しました。"));
                return;
            case ["status"]: PrintStatus(); return;
            case ["bench" or "benchmark", .. var options]: BenchmarkCommand(options); return;
            case ["standalone", "on" or "off"]:
                config.Standalone = words[1] == "on";
                if (config.Standalone) config.Disabled = false;
                break;
            case ["remove", var key]:
                RemoveCaller(key);
                PrintStatus();
                return;
            case ["set", var key, ..] when !CallerUsage.IsCaller(key):
                chat.Print(T("移動エンジンと NavAdapter は呼び出し元に指定できません。"));
                return;
            default:
                if (!config.Configure(words)) { chat.Print(Help); return; }
                if (config.Disabled) benchRequest = null;
                if (config.Disabled && bench.Active)
                    bench.Cancel("stopped", e => (Volatile.Read(ref changed) & ChangedFlag(e)) == 0);
                break;
        }
        ApplySettings();
        PrintStatus();
    }

    private void RemoveCaller(string key)
    {
        config.Routes.Remove(key);
        config.Movement.Remove(key);
        usage.Forget(key);
        ApplySettings();
    }

    private void ApplySettings()
    {
        SaveSettings();
        rowsDirty = true;
        nextRefresh = 0;
        if (enabled && (!Requested || SwitchStandalone) && !InUse)
            Detach(bridgeMarker is not { HasFunction: false });
        if (!enabled && Volatile.Read(ref changed) == 0) Attach();
    }

    private void SaveSettings()
    {
        try
        {
            pi.SavePluginConfig(config);
            saveFailed = false;
        }
        catch (Exception ex)
        {
            saveFailed = true;
            log.Warning(ex, "Cannot save NavAdapter settings");
        }
    }

    private string Mode => standalone ? "standalone" : enabled ? (minimal || backends.Bridge || backends.Mtr || backends.NavReborn || backends.Ariadne ? "multi" : "dual") : attachFailed ? "conflict" : "inactive";

    // Read-only health check used by the CLI. Do not expose caller names or change preferences.
    private object ReadStatus()
    {
        if (!framework.IsInFrameworkUpdateThread) throw new InvalidOperationException("Framework thread required");
        bool navex = Loaded("Navex");
        return new Dictionary<string, object>
        {
            ["mode"] = Mode,
            ["gates"] = slots.Count,
            ["standaloneEnabled"] = config.Standalone,
            ["nativeLoaded"] = Loaded("vnavmesh"),
            ["navexLoaded"] = navex,
            ["navexReady"] = navex && !attachFailed && transport.ReadyForAll.Get(),
            ["standaloneReady"] = Accepting && transport.ReadyForAll.Get(),
            ["mtrLoaded"] = backends.Mtr,
            ["navRebornLoaded"] = backends.NavReborn,
            ["ariadneLoaded"] = backends.Ariadne,
            ["busy"] = InUse || (navex && !attachFailed && transport.Current != 0),
            ["pending"] = Pending,
            ["paths"] = planner.Successes + queries.Successes + direct.Successes,
            ["accepted"] = moves.Accepted + (router?.DirectAccepted ?? 0) + (router?.MtrAccepted ?? 0),
            ["fallbacks"] = planner.Fallbacks + moves.Fallbacks + queries.Fallbacks + direct.Fallbacks +
                (router?.MtrFallbacks ?? 0) + (router?.DirectFallbacks ?? 0),
            ["failed"] = planner.Failures + moves.Rejections,
            ["saveFailed"] = saveFailed
        };
    }

    private void PrintStatus()
    {
        string host = standalone ? "Navex" : enabled && minimal ? "local" : backends.AriadneHost ? "Ariadne bridge" :
            backends.Bridge ? "MTR bridge" : backends.Vnavmesh ? "vnavmesh" : "none";
        var effective = standalone ? StandaloneEngine(null).ToString() :
            enabled && (!minimal || backends.Loaded(config.DefaultEngine)) ? backends.Resolve(config.DefaultEngine).ToString() : host;
        chat.Print($"NavAdapter mode={Mode} standalone={config.Standalone} gates={slots.Count} " +
            $"host={host} default={config.DefaultEngine} effective={effective} routed={enabled} last={last}");
        chat.Print($"Navex={backends.Navex} MTR={backends.Mtr} NavReborn={backends.NavReborn} Ariadne={backends.Ariadne}");
        chat.Print($"Paths pending={Pending} Navex={planner.Successes} MTR={queries.Successes} direct={direct.Successes} " +
            $"fallback={planner.Fallbacks + queries.Fallbacks + direct.Fallbacks} failed={planner.Failures}");
        chat.Print($"SimpleMove current={router?.Status ?? "-"} Navex={moves.Accepted} MTR={router?.MtrAccepted ?? 0} " +
            $"direct={router?.DirectAccepted ?? 0} infoReads={moves.InfoReads} infoReuses={moves.InfoReuses}");
        foreach (var rule in config.Routes)
            chat.Print($"{rule.Key} -> {rule.Value} {config.Movement.GetValueOrDefault(rule.Key)}");
    }

    private void Detach(bool restore)
    {
        Interlocked.Increment(ref queryGeneration);
        if (standalone) moves.ResetPathSettings();
        enabled = standalone = minimal = false;
        nextRefresh = 0;
        foreach (var slot in slots)
            try { slot.Detach(restore); } catch (Exception ex) { Warn(ex); }
        slots.Clear();
        bridgeMarker = null;
        hostReady = null;
        hostQuery = null;
        hostMove = null;
        hostStop = hostCancel = null;
        router = null;
    }

    private void Reset(int changes, bool bridgeGone)
    {
        bool sameNavex = (changes & NavexChanged) == 0;
        bool sameMtr = (changes & MtrChanged) == 0;
        bool sameAriadne = (changes & AriadneChanged) == 0;
        if (bench.Active) bench.Cancel("providers_changed", e => (changes & ChangedFlag(e)) == 0);
        router?.Reset(sameMtr && (!bridgeGone || Loaded("MappingTheRealm")), (changes & RebornChanged) == 0, sameAriadne);
        direct.Cancel(null, true);
        moves.Reset(sameNavex);
        planner.Reset(sameNavex);
        queries.Reset();
        // MTR only unregisters delegates it still owns. Never restore a stale
        // MTR delegate after the bridge or the plugin itself was unloaded.
        Detach(backends.Bridge ? (backends.AriadneHost ? sameAriadne : sameMtr) && !bridgeGone && (changes & VnavChanged) == 0
                               : (changes & VnavChanged) == 0);
    }

    public void Dispose()
    {
        pi.UiBuilder.Draw -= Draw;
        pi.UiBuilder.OpenMainUi -= OpenSettings;
        pi.UiBuilder.OpenConfigUi -= OpenPreferences;
        try { statusSlot.Dispose(); } catch (Exception ex) { Warn(ex); }
        framework.Update -= Update;
        pi.ActivePluginsChanged -= Changed;
        commands.RemoveHandler(Command);
        Reset(Volatile.Read(ref changed), bridgeMarker is { HasFunction: false });
    }
}
