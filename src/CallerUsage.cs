namespace NavAdapter;

[Flags]
internal enum IpcUsage
{
    Unknown = 0,
    Pathfind = 1,
    SimpleMove = 2,
    Waypoints = 4,
}

// Only actual requests count. Status polling and stop calls reveal no movement capability.
internal sealed class CallerUsage
{
    private readonly Dictionary<string, IpcUsage> seen = new(StringComparer.OrdinalIgnoreCase);
    public IEnumerable<string> Names => seen.Keys;
    public IpcUsage this[string caller] => seen.GetValueOrDefault(caller);

    public static bool IsCaller(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        !name.Equals("vnavmesh", StringComparison.OrdinalIgnoreCase) &&
        !name.Equals("Navex", StringComparison.OrdinalIgnoreCase) &&
        !name.Equals("NavReborn", StringComparison.OrdinalIgnoreCase) &&
        !name.Equals("MappingTheRealm", StringComparison.OrdinalIgnoreCase) &&
        !name.Equals("Ariadne", StringComparison.OrdinalIgnoreCase) &&
        !name.Equals("NavAdapter", StringComparison.OrdinalIgnoreCase);

    public void Forget(string name) => seen.Remove(name);

    public bool Record(string? caller, IpcUsage request)
    {
        if (caller == null || !IsCaller(caller)) return false;
        var previous = this[caller];
        var combined = previous | request;
        if (combined == previous) return false;
        seen[caller] = combined;
        return true;
    }

    public bool CanConfigureMove(string caller, bool navexSelected) =>
        navexSelected && (this[caller] & IpcUsage.SimpleMove) != 0;
}
