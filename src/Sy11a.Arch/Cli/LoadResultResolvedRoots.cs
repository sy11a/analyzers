namespace Sy11a.Arch.Cli;

// LoadResultRoots resolved through every link (#1369 S2b). `Packages` are
// the packages roots (#1369 S3: the run's packages folder and the host's
// packages root, NuGet's fallback folder; the host's own folder off the
// sandboxed platform).
internal sealed record LoadResultResolvedRoots(string Repository, IReadOnlyList<string> Packages, string Dotnet)
{
    public IReadOnlyList<string> For(LoadResultPathScope scope)
        => scope is LoadResultPathScope.Repository ? [Repository] : [Repository, .. Packages, Dotnet];
}
