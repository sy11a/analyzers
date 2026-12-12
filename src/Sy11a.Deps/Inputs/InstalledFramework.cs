namespace Sy11a.Deps.Inputs;

// One shared framework of the root (case 0011 R-060):
// `Microsoft.NETCore.App 8.0.11 [<dir>]` as `dotnet --list-runtimes` wrote
// it, with `Directory` the directory of that installed version itself
// (<dir>/<version>). A record, because the entry is data with value
// equality.
internal sealed record InstalledFramework(string Name, string Version, string Directory);
