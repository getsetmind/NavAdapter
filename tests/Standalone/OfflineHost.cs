using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using NavAdapter;
using System.Numerics;
using System.Reflection;

// Only Navex is listed. No running game, vnavmesh manifest, native handlers or game DLLs.
internal sealed class OfflineHost
{
    public readonly Dictionary<string,TestChannel> Channels = [];
    public readonly Settings Config = new() { Standalone = true };
    public bool Ready = true, Transition;
    public string? MissingIpc;
    public ulong Current;
    public int Cancelled, Released;
    public List<string> Warnings = [];
    private DateTime now = DateTime.UtcNow;
    private Delegate? update;
    private CommandInfo? command;
    private ulong nextId;

    public int Registrations => Channels.Count(c => c.Key.StartsWith("vnavmesh.") &&
        (c.Value.Func != null || c.Value.Action != null));
    public T Fn<T>(string suffix) where T : Delegate => (T)Channels["vnavmesh." + suffix].Func!;
    public T Act<T>(string suffix) where T : Delegate => (T)Channels["vnavmesh." + suffix].Action!;
    public Dictionary<string,object> Status() =>
        (Dictionary<string,object>)Channels["NavAdapter.MCP.Status"].Func!.DynamicInvoke()!;
    public void Command(string args) => command!.Handler("/navadapter", args);

    public void Tick()
    {
        now = now.AddMilliseconds(16);
        update?.DynamicInvoke(new object?[] { null });
    }

    public Plugin Load()
    {
        var navex = Mock<IExposedPlugin>((m,_) => m.Name switch
        {
            "get_IsLoaded" => true, "get_InternalName" => "Navex", _ => null
        });
        var player = Mock<IPlayerCharacter>((m,_) => m.Name == "get_Position" ? Vector3.Zero : null);
        object? ui = null;
        var pi = Mock<IDalamudPluginInterface>((m,a) => m.Name switch
        {
            "get_InstalledPlugins" => new[] { navex },
            "get_UiBuilder" => ui ??= Stub.CreateFor(m.ReturnType, (_,_) => null),
            "GetPluginConfig" => Config,
            "GetIpcProvider" or "GetIpcSubscriber" => Gate((string)a[0]!, m.ReturnType),
            _ => null
        });
        var framework = Mock<IFramework>((m,a) =>
        {
            if (m.Name == "add_Update") update = (Delegate?)a[0];
            if (m.Name == "remove_Update") update = null;
            return m.Name switch
            {
                "get_IsInFrameworkUpdateThread" => true,
                "get_LastUpdateUTC" => now,
                _ => null
            };
        });
        var commands = Mock<ICommandManager>((m,a) =>
        {
            if (m.Name == "AddHandler") command = (CommandInfo)a[1]!;
            return true;
        });
        var log = Mock<IPluginLog>((m,a) =>
        {
            if (m.Name == "Warning") Warnings.Add(string.Join(" ", a));
            return null;
        });
        var plugin = new Plugin(pi, framework, commands, Mock<IChatGui>((_,_) => null), log,
            Mock<ICondition>((_,_) => Transition), Mock<IObjectTable>((_,_) => player),
            Mock<IClientState>((m,_) => m.Name == "get_TerritoryType" ? 11u : null));
        Tick();
        return plugin;
    }

    public TestChannel Channel(string name)
    {
        if (!Channels.TryGetValue(name, out var channel)) Channels[name] = channel = new();
        return channel;
    }

    private object Gate(string name, Type type)
    {
        var channel = Channel(name);
        var gate = Stub.CreateFor(type, (m,a) => m.Name switch
        {
            "GetContext" => null,
            "get_HasFunction" or "get_HasAction" => name.StartsWith("Navex.") && name != MissingIpc,
            "RegisterFunc" => channel.Func = (Delegate)a[0]!,
            "RegisterAction" => channel.Action = (Delegate)a[0]!,
            "UnregisterFunc" => channel.Func = null,
            "UnregisterAction" => channel.Action = null,
            "InvokeFunc" or "InvokeAction" => InvokeNavex(name, a),
            _ => throw new NotSupportedException(m.Name)
        });
        ((Stub)gate).Bind(channel);
        return gate;
    }

    private object? InvokeNavex(string name, object?[] args)
    {
        switch (name)
        {
            case "Navex.Nav.SessionEpoch": return 1L;
            case "Navex.Nav.IsGroundReady":
            case "Navex.Nav.IsReady": return Ready;
            case "Navex.Nav.IsFlightReady": return false;
            case "Navex.Nav.GroundProgress": return Ready ? -1f : .6f;
            case "Navex.Nav.FlightProgress": return -1f;
            case "Navex.Nav.Reload":
            case "Navex.Nav.Rebuild": Ready = false; return true;
            case "Navex.Move.CurrentPlanID": return Current;
            case "Navex.Move.To": return Current = ++nextId;
            case "Navex.Move.SetPaused": return null;
            case "Navex.Plan.Create": return ++nextId;
            case "Navex.Plan.GetInfo": return (2,1,0,1,0,(Vector3?)Vector3.One,new List<Vector3> { Vector3.One });
            case "Navex.Plan.Cancel": Cancelled++; return true;
            case "Navex.Plan.Release":
                if (Current == (ulong)args[0]!) Current = 0;
                Released++;
                return null;
            default: throw new InvalidOperationException("Unexpected IPC dependency " + name);
        }
    }

    private static T Mock<T>(Func<MethodInfo,object?[],object?> call) where T : class =>
        (T)Stub.CreateFor(typeof(T), call);
}

public sealed class TestChannel
{
    public Delegate? Func { get; set; }
    public Delegate? Action { get; set; }
}

public class Stub : DispatchProxy
{
    protected TestChannel? Channel { get; private set; }
    private Func<MethodInfo,object?[],object?> call = null!;
    public static object CreateFor(Type type, Func<MethodInfo,object?[],object?> call)
    {
        var stub = (Stub)Create(type, typeof(Stub));
        stub.call = call;
        return stub;
    }
    public void Bind(TestChannel value) => Channel = value;
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => call(targetMethod!, args ?? []);
}
