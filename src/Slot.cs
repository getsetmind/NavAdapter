using System.Reflection;

namespace NavAdapter;

// Reflection is used only when attaching and detaching, never on a request.
internal sealed class ChannelMember<T>(object provider) where T : Delegate
{
    private readonly object channel = FindChannel(provider);
    private static readonly string Member = typeof(T).GetMethod("Invoke")!.ReturnType == typeof(void) ? "Action" : "Func";
    private PropertyInfo? function;

    private static object FindChannel(object provider)
    {
        for (var t = provider.GetType(); t != null; t = t.BaseType)
        {
            var p = t.GetProperty("Channel", BindingFlags.NonPublic | BindingFlags.Instance |
                                             BindingFlags.DeclaredOnly);
            if (p?.GetValue(provider) is object value) return value;
        }
        throw new NotSupportedException("Missing Dalamud IPC Channel");
    }

    public object? Read() => (function ??= channel.GetType().GetProperty(Member)
        ?? throw new NotSupportedException($"Missing Dalamud IPC {Member}")).GetValue(channel);
}

// Only publish into an empty channel. A later provider (e.g. a returning vnavmesh)
// owns its replacement and must survive our cleanup, including partial startup.
internal sealed class PublishedSlot<T>(object provider, Action<T> register, Action unregister,
                                     T handler) : IDisposable where T : Delegate
{
    private readonly ChannelMember<T> member = new(provider);
    private bool registered;

    public void Publish()
    {
        if (registered || member.Read() != null)
            throw new InvalidOperationException($"IPC already registered for {typeof(T)}");
        registered = true;
        register(handler);
        if (!ReferenceEquals(member.Read(), handler))
            throw new InvalidOperationException($"IPC registration changed for {typeof(T)}");
    }

    public void Dispose()
    {
        if (registered && ReferenceEquals(member.Read(), handler)) unregister();
        registered = false;
    }
}

// The channel is shared with existing subscribers. Never re-invoke it from its own handler.
internal sealed class Slot<T>(object provider, Action<T> register, Func<T,T> wrap,
                              Func<T,bool> isOriginal) : IDisposable where T : Delegate
{
    private readonly ChannelMember<T> member = new(provider);
    private T? original, installed;
    public bool Active => installed != null && ReferenceEquals(member.Read(), installed);

    public void Refresh()
    {
        if (Active) return;
        original = installed = null;
        if (member.Read() is not T current || !isOriginal(current)) return;
        var next = wrap(current);
        if (!ReferenceEquals(member.Read(), current)) return;
        original = current;
        installed = next;
        register(next);
    }

    public void Dispose()
    {
        if (Active && original != null) register(original);
        original = installed = null;
    }
}
