using System.Runtime.Loader;

// Resolve the installed SDK in-process without copying any game or plugin binaries.
var directory = Environment.GetEnvironmentVariable("DALAMUD_HOME") ??
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher", "addon", "Hooks", "dev");
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    var path = Path.GetFullPath(Path.Combine(directory, name.Name + ".dll"));
    return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
};
StandaloneSpecs.Run();
