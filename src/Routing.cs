namespace NavAdapter;

public enum Engine { Vnavmesh, Navex, Mtr, NavReborn, Ariadne }

public class Routing
{
    public int Version { get; set; } = 1;
    public string Language { get; set; } = "ja";
    public bool Standalone { get; set; }
    public Engine DefaultEngine { get; set; }
    public Dictionary<string, Engine> Routes { get; set; } = new();
    public Dictionary<string, string> Movement { get; set; } = new();
    public bool Disabled { get; set; }

    // v0.4 serialized these as booleans. Keep their original types for Dalamud's deserializer.
    public bool PreferNavex { get; set; }
    public Dictionary<string, bool> Overrides { get; set; } = new();

    internal bool Migrate()
    {
        Routes = new(Routes, StringComparer.OrdinalIgnoreCase);
        Movement = new(Movement, StringComparer.OrdinalIgnoreCase);
        if (Version >= 2) return false;
        if (PreferNavex) DefaultEngine = Engine.Navex;
        foreach (var (key, value) in Overrides)
            Routes[key] = value ? Engine.Navex : Engine.Vnavmesh;
        Overrides.Clear();
        PreferNavex = false;
        Version = 2;
        return true;
    }

    internal Engine Select(string? caller) => caller != null && Routes.TryGetValue(caller, out var choice)
        ? choice : DefaultEngine;

    internal MoveOptions Options(string? caller) =>
        caller != null && Movement.TryGetValue(caller, out var text) &&
        MoveOptions.TryParse(text.Split(' '), out var options) ? options : default;

    internal static Engine? Parse(string text) => text switch
    {
        "vnavmesh" => Engine.Vnavmesh,
        "navex" => Engine.Navex,
        "mtr" or "mappingtherealm" => Engine.Mtr,
        "navreborn" or "nr" => Engine.NavReborn,
        "ariadne" => Engine.Ariadne,
        _ => null
    };

    internal bool Configure(string[] args)
    {
        switch (args)
        {
            case ["off"]:
                Routes.Clear();
                Movement.Clear();
                DefaultEngine = Engine.Vnavmesh;
                Standalone = false;
                Disabled = true;
                return true;
            case [var value] when Parse(value) is { } engine:
                DefaultEngine = engine;
                break;
            case ["set", var key, "default"]:
                Routes.Remove(key);
                Movement.Remove(key);
                break;
            case ["set", var key, var value] when Parse(value) is { } engine:
                Routes[key] = engine;
                Movement.Remove(key);
                break;
            case ["set", var key, "navex", .. var extra] when MoveOptions.TryParse(extra, out var rule):
                Routes[key] = Engine.Navex;
                Movement[key] = rule.ToString();
                break;
            default:
                return false;
        }
        Disabled = false;
        return true;
    }

    internal bool Needed(bool bridge) => !Disabled && (bridge || DefaultEngine != Engine.Vnavmesh ||
        Routes.Values.Any(engine => engine != Engine.Vnavmesh));
}

internal readonly record struct Backends(bool Vnavmesh, bool Mtr, bool Navex,
    bool NavReborn = false, bool Ariadne = false, bool AriadneHost = false, bool MtrHost = true)
{
    internal bool Bridge => !Vnavmesh && ((Mtr && MtrHost) || AriadneHost);
    internal Engine Native => AriadneHost ? Engine.Ariadne : Bridge ? Engine.Mtr : Engine.Vnavmesh;
    internal bool Loaded(Engine engine) => engine switch
    {
        Engine.Vnavmesh => Vnavmesh && !AriadneHost,
        Engine.Navex => Navex,
        Engine.Mtr => Mtr,
        Engine.NavReborn => NavReborn,
        Engine.Ariadne => Ariadne,
        _ => false
    };
    internal Engine Resolve(Engine engine) => Loaded(engine) ? engine : Native;
}
