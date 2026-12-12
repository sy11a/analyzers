namespace Sy11a.Deps.Inputs;

// One SDK of the root (case 0011 R-060): `8.0.404 [<dir>]` as
// `dotnet --list-sdks` wrote it, with `Directory` the directory of that
// installed SDK itself (<dir>/<version>). A record, because the entry is
// data with value equality.
internal sealed record InstalledSdk(string Version, string Directory);
