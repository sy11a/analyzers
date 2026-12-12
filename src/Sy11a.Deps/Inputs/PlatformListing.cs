namespace Sy11a.Deps.Inputs;

// The installed platform of one dotnet root (case 0011 R-060, plan ruling
// "Which platform `host` reads"): the root itself — a report of the
// platform names the root it checked — and every shared framework and
// every SDK the root's own `dotnet` listed, with the directory of each
// installed version. A record, because the listing is data with value
// equality, and both lists keep the order dotnet answered in.
internal sealed record PlatformListing(
    string Root,
    IReadOnlyList<InstalledFramework> Frameworks,
    IReadOnlyList<InstalledSdk> Sdks);
