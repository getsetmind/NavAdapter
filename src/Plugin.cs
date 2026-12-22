using System.Numerics;
using Dalamud.Configuration;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Route = System.Threading.Tasks.Task<System.Collections.Generic.List<System.Numerics.Vector3>>;

namespace NavAdapter;

public sealed class Settings : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public string Language { get; set; } = "ja";
    public Dictionary<string,string> Movement { get; set; } = new();
    public bool PreferNavex { get; set; }
    public bool Standalone { get; set; }
    public Dictionary<string,bool> Overrides { get; set; } = new();
}

public sealed partial class Plugin : IDalamudPlugin
{
    private const string Command = "/navadapter";
    private const string Help = "/navadapter [ui | diagnostics | settings | lang <ja|en|zh> | status | standalone <on|off> | vnavmesh | navex | set <InternalName> <navex|vnavmesh|default> [auto|ground|flight|hybrid] [mount] | remove <InternalName> | off]";
    private readonly IDalamudPluginInterface pi;
    private readonly IFramework framework;
    private readonly ICommandManager commands;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly IObjectTable objects;
    private readonly FrameFlag inWorld;
    private readonly Settings config;
    private readonly CallerUsage usage = new();
    private readonly List<IDisposable> slots = [];
    private readonly PublishedSlot<Func<object>> statusSlot;
    private Planner planner;
    private NavexPlans transport;
    private readonly IMount mount;
    private SimpleMove moves;
    private const int NavexChanged = 1, VnavChanged = 2;
    private int changed = NavexChanged;
    private bool DualRequested => config.PreferNavex || config.Overrides.ContainsValue(true);
    private bool Requested => standalone ? config.Standalone : DualRequested;
    private bool CanRoute => framework.IsInFrameworkUpdateThread && enabled && Volatile.Read(ref changed) == 0;
    private bool enabled, standalone, attachFailed;
    private string last = "-";

    public Plugin(IDalamudPluginInterface pi, IFramework framework, ICommandManager commands,
        IChatGui chat, IPluginLog log, ICondition condition, IObjectTable objects)
    {
        mount = new GameMount(condition, objects);
        this.objects = objects;
        this.pi = pi;
        this.framework = framework;
        inWorld = new(FrameStamp, () => !condition[ConditionFlag.BetweenAreas] &&
            !condition[ConditionFlag.BetweenAreas51] && objects.LocalPlayer != null);
        this.commands = commands;
        this.chat = chat;
        this.log = log;
        config = pi.GetPluginConfig() as Settings ?? new();
        locale = new(config.Language);
        transport = new(pi, FrameStamp);
        planner = NewPlanner();
        moves = NewMoves();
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
    private Planner NewPlanner() => new(transport, ex => log.Warning(ex, "Navex IPC failure"));

    private SimpleMove NewMoves() => new(transport, ex => log.Warning(ex, "Navex movement failure"), mount,
        () => Environment.TickCount64, FrameStamp);

    private void Changed(IActivePluginsChangedEventArgs args)
    {
        foreach (var name in args.AffectedInternalNames)
        {
            if (name.Equals("Navex", StringComparison.OrdinalIgnoreCase))
                Interlocked.Or(ref changed, NavexChanged);
            if (name.Equals("vnavmesh", StringComparison.OrdinalIgnoreCase))
                Interlocked.Or(ref changed, VnavChanged);
        }
    }

    private void Update(IFramework _)
    {
        int changes = Interlocked.Exchange(ref changed, 0);
        if (changes != 0)
        {
            bool sameNavex = (changes & NavexChanged) == 0;
            moves.Reset(sameNavex);
            planner.Reset(sameNavex);
            Detach();
            transport = new(pi, FrameStamp);
            planner = NewPlanner();
            moves = NewMoves();
            Attach();
        }
        if (standalone && (planner.Count > 0 || moves.RetainHandlers) && !inWorld.Get())
        {
            // Navex can still expose the previous map for part of a scene change.
            // Never carry a queued waypoint or a pending answer into the new zone.
            Interlocked.Increment(ref queryGeneration);
            planner.Reset(true);
            moves.Reset(true);
        }
        else
        {
            planner.Tick();
            moves.Tick();
        }
        if (windowOpen && Environment.TickCount64 >= nextRefresh) RefreshPanel();
        if (enabled && !Requested && !moves.RetainHandlers && planner.Count == 0) Detach();
    }

    private bool Loaded(string name) => pi.InstalledPlugins.Any(p => p.IsLoaded &&
        string.Equals(p.InternalName, name, StringComparison.OrdinalIgnoreCase));

    private void Attach()
    {
        attachFailed = false;
        if (!Loaded("Navex")) return;
        bool nativeLoaded = Loaded("vnavmesh");
        if (nativeLoaded ? !DualRequested : !config.Standalone) return;
        try
        {
            if (!nativeLoaded)
            {
                AttachStandalone();
                standalone = enabled = true;
                return;
            }
            var basic = pi.GetIpcProvider<Vector3,Vector3,bool,Route>("vnavmesh.Nav.Pathfind");
            Add<Func<Vector3,Vector3,bool,Route>>(basic, basic.RegisterFunc,
                orig => (a,b,f) => Query(basic, new(a,b,f,0), default, () => orig(a,b,f)));
            var range = pi.GetIpcProvider<Vector3,Vector3,bool,float,Route>("vnavmesh.Nav.PathfindWithTolerance");
            Add<Func<Vector3,Vector3,bool,float,Route>>(range, range.RegisterFunc,
                orig => (a,b,f,r) => Query(range, new(a,b,f,r), default, () => orig(a,b,f,r)));
            var ct = pi.GetIpcProvider<Vector3,Vector3,bool,CancellationToken,Route>("vnavmesh.Nav.PathfindCancelable");
            Add<Func<Vector3,Vector3,bool,CancellationToken,Route>>(ct, ct.RegisterFunc,
                orig => (a,b,f,t) => Query(ct, new(a,b,f,0), t, () => orig(a,b,f,t)));
            AttachMovement();
            enabled = true;
        }
        catch (Exception ex)
        {
            Detach();
            attachFailed = true;
            log.Warning(ex, "Could not register NavAdapter IPC. Released owned handlers.");
        }
    }

    private void Add<T>(object provider, Action<T> register, Func<T,T> wrap) where T : Delegate
    {
        var slot = new Slot<T>(provider, register, wrap, d =>
            d.GetInvocationList().Length == 1 &&
            string.Equals(d.Method.Module.Assembly.GetName().Name, "vnavmesh", StringComparison.OrdinalIgnoreCase));
        slots.Add(slot);
        slot.Refresh();
        if (!slot.Active) throw new InvalidOperationException($"Unexpected handler for {typeof(T)}");
    }

    private void AttachMovement()
    {
        Func<bool>? finding = null, running = null;
        var progress = pi.GetIpcProvider<bool>("vnavmesh.SimpleMove.PathfindInProgress");
        Add<Func<bool>>(progress, progress.RegisterFunc, original =>
        {
            finding = original;
            return () => CanRoute ? moves.Observe(true, original) : original();
        });
        var active = pi.GetIpcProvider<bool>("vnavmesh.Path.IsRunning");
        Add<Func<bool>>(active, active.RegisterFunc, original =>
        {
            running = original;
            return () => CanRoute ? moves.Observe(false, original) : original();
        });
        bool NativeBusy() => finding!() || running!();
        bool Start(ICallGateProvider source, Vector3 dest, bool fly, float tolerance, Func<bool> original)
        {
            if (!CanRoute) return moves.RetainHandlers ? false : original();
            bool prefer = Prefer(source, IpcUsage.SimpleMove, out var name);
            return moves.Start(name, prefer, dest, fly, tolerance, NativeBusy, original,
                prefer ? Options(name) : default);
        }
        var to = pi.GetIpcProvider<Vector3,bool,bool>("vnavmesh.SimpleMove.PathfindAndMoveTo");
        Add<Func<Vector3,bool,bool>>(to, to.RegisterFunc, orig =>
            (dest, fly) => Start(to, dest, fly, 0, () => orig(dest, fly)));
        var close = pi.GetIpcProvider<Vector3,bool,float,bool>("vnavmesh.SimpleMove.PathfindAndMoveCloseTo");
        Add<Func<Vector3,bool,float,bool>>(close, close.RegisterFunc, orig =>
            (dest, fly, range) => Start(close, dest, fly, range, () => orig(dest, fly, range)));

        foreach (var suffix in new[] { "Nav.PathfindCancelAll", "Path.Stop" })
        {
            var stop = pi.GetIpcProvider<object>("vnavmesh." + suffix);
            Add<Action>(stop, stop.RegisterAction, original => () =>
            {
                if (CanRoute) moves.Stop(stop.GetContext()?.SourcePlugin?.InternalName, original);
                else if (!moves.RetainHandlers) original();
            });
        }
    }

    private MoveOptions Options(string? name)
    {
        if (name != null && config.Movement.TryGetValue(name.ToLowerInvariant(), out var rule)
            && MoveOptions.TryParse(rule.Split(' '), out var options)) return options;
        return default;
    }

    private bool Prefer(ICallGateProvider provider, IpcUsage request, out string? name)
    {
        name = provider.GetContext()?.SourcePlugin?.InternalName;
        if (usage.Record(name, request)) rowsDirty = true;
        bool prefer = name != null && config.Overrides.TryGetValue(name.ToLowerInvariant(), out var choice)
            ? choice : config.PreferNavex;
        last = $"{name ?? "?"} -> {(prefer ? "Navex preferred" : "vnavmesh")}";
        return prefer;
    }

    private Route Query(ICallGateProvider provider, Request request, CancellationToken token, Func<Route> original)
    {
        if (!CanRoute) return original();
        return Prefer(provider, IpcUsage.Pathfind, out _) ? planner.Start(request, token, original) : original();
    }

    private void OnCommand(string _, string args)
    {
        switch (args.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            case []: windowOpen = !windowOpen; nextRefresh = 0; return;
            case ["ui"]: OpenSettings(); return;
            case ["diagnostics"]: OpenSettings(); page = Page.Diagnostics; return;
            case ["settings"]: OpenPreferences(); return;
            case ["lang", var code] when Localization.Codes.Contains(code):
                SetLanguage(code);
                chat.Print(T(saveFailed ? "設定を保存できませんでした。" : "表示言語を変更しました。"));
                return;
            case ["status"]: PrintStatus(); return;
            case ["standalone", var state] when state is "on" or "off":
                config.Standalone = state == "on"; break;
            case ["off"]: config.Movement.Clear(); config.Overrides.Clear(); config.PreferNavex = config.Standalone = false; break;
            case ["navex"]: config.PreferNavex = true; break;
            case ["vnavmesh"]: config.PreferNavex = false; break;
            case ["remove", var key]:
                RemoveCaller(key);
                PrintStatus();
                return;
            case ["set", var key, "default"]:
                config.Overrides.Remove(key);
                config.Movement.Remove(key);
                break;
            case ["set", var key, ..] when !CallerUsage.IsCaller(key):
                chat.Print(T("vnavmesh、Navex、NavAdapter は呼び出し元に指定できません。"));
                return;
            case ["set", var key, "navex", .. var options] when MoveOptions.TryParse(options, out var rule):
                config.Overrides[key] = true;
                config.Movement[key] = rule.ToString();
                break;
            case ["set", var key, var mode] when mode is "navex" or "vnavmesh":
                config.Movement.Remove(key);
                config.Overrides[key] = mode == "navex"; break;
            default: chat.Print(Help); return;
        }
        ApplySettings();
        PrintStatus();
    }

    private void RemoveCaller(string key)
    {
        config.Overrides.Remove(key);
        config.Movement.Remove(key);
        usage.Forget(key);
        ApplySettings();
    }

    private void ApplySettings()
    {
        SaveSettings();
        rowsDirty = true;
        nextRefresh = 0;
        // Already submitted requests keep their chosen engine.
        if (enabled && !Requested && !moves.RetainHandlers && planner.Count == 0) Detach();
        else if (!enabled) Attach();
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

    private string Mode => standalone ? "standalone" : enabled ? "dual" : attachFailed ? "conflict" : "inactive";

    // Read-only health check used by the CLI. Do not expose caller names or change preferences.
    private object ReadStatus()
    {
        if (!framework.IsInFrameworkUpdateThread) throw new InvalidOperationException("Framework thread required");
        bool navex = Loaded("Navex");
        return new Dictionary<string,object>
        {
            ["mode"] = Mode, ["gates"] = slots.Count, ["standaloneEnabled"] = config.Standalone,
            ["nativeLoaded"] = Loaded("vnavmesh"), ["navexLoaded"] = navex,
            ["navexReady"] = navex && !attachFailed && transport.ReadyForAll.Get(),
            ["standaloneReady"] = Accepting && transport.ReadyForAll.Get(),
            ["busy"] = planner.Count > 0 || moves.RetainHandlers || (navex && !attachFailed && transport.Current != 0),
            ["pending"] = planner.Count, ["paths"] = planner.Successes, ["accepted"] = moves.Accepted,
            ["fallbacks"] = planner.Fallbacks + moves.Fallbacks,
            ["failed"] = planner.Failures + moves.Rejections, ["saveFailed"] = saveFailed
        };
    }

    private void PrintStatus()
    {
        string engine = standalone || (enabled && config.PreferNavex) ? "Navex" : Loaded("vnavmesh") ? "vnavmesh" : "-";
        chat.Print($"NavAdapter mode={Mode} standalone={config.Standalone} gates={slots.Count} " +
            $"default={engine} routed={enabled} " +
            $"pending={planner.Count} Navex={planner.Successes} fallback={planner.Fallbacks} failed={planner.Failures} last={last}");
        chat.Print($"SimpleMove current={moves.Status} accepted={moves.Accepted} fallback={moves.Fallbacks} " +
            $"rejected={moves.Rejections} infoReads={moves.InfoReads} infoReuses={moves.InfoReuses}");
        foreach (var rule in config.Overrides)
            chat.Print($"{rule.Key} -> {(standalone || rule.Value ? "Navex" : "vnavmesh")} {config.Movement.GetValueOrDefault(rule.Key)}");
    }

    private void Detach()
    {
        Interlocked.Increment(ref queryGeneration);
        if (standalone) moves.ResetPathSettings();
        enabled = standalone = false;
        nextRefresh = 0;
        last = "-";
        foreach (var slot in slots)
            try { slot.Dispose(); } catch (Exception ex) { log.Warning(ex, "Unable to restore IPC"); }
        slots.Clear();
    }

    public void Dispose()
    {
        pi.UiBuilder.Draw -= Draw;
        pi.UiBuilder.OpenMainUi -= OpenSettings;
        pi.UiBuilder.OpenConfigUi -= OpenPreferences;
        framework.Update -= Update;
        pi.ActivePluginsChanged -= Changed;
        commands.RemoveHandler(Command);
        try { statusSlot.Dispose(); } catch (Exception ex) { log.Warning(ex, "Unable to release status IPC"); }
        Detach();
        bool sameNavex = (Volatile.Read(ref changed) & NavexChanged) == 0;
        moves.Reset(sameNavex);
        planner.Reset(sameNavex);
    }
}
