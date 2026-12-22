using System.Numerics;

namespace NavAdapter;

// Only the Navex transport encodes these choices as integer IPC arguments.
internal enum Travel { Auto, Ground, Flight, Hybrid }

internal readonly record struct MoveOptions(Travel Mode, bool Mount)
{
    public Travel Resolve(bool fly) => Mode == Travel.Auto ? (fly ? Travel.Flight : Travel.Ground) : Mode;

    public static bool TryParse(string[] args, out MoveOptions value)
    {
        value = default;
        if (args is not ([_] or [_, "mount"])) return false;
        var mode = args[0] switch
        {
            "ground" => Travel.Ground,
            "flight" => Travel.Flight,
            "hybrid" => Travel.Hybrid,
            "auto" => Travel.Auto,
            _ => (Travel?)null
        };
        if (mode == null || (mode == Travel.Ground && args.Length == 2)) return false;
        value = new(mode.Value, args.Length == 2);
        return true;
    }

    public override string ToString() => Mode.ToString().ToLowerInvariant() + (Mount ? " mount" : "");
}

internal readonly record struct MoveStep(int State, bool NeedsFlight, string? ActionLabel = null,
    List<Vector3>? Remaining = null);

internal interface IMount
{
    bool Mounted { get; }
    bool TrySummon();
}
