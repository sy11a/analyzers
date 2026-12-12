using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The roots a file the load result names may lie under (#1369 S2b, ruling
// Q2 of 2026-11-22): the repository, the packages roots of the load's
// restore (contentFiles, package globalconfigs, package references) - since
// #1369 S3 the run's packages folder the restore downloaded into and the
// host's packages root it read as NuGet's fallback folder, both bound
// read-only in the load - and the trusted dotnet root (the ref packs, the
// SDK globalconfigs). Project files and project-reference targets are held
// to the repository alone. This is a tightening against the in-process
// load, which compiled whatever the design-time build named; widening it
// loosens the gate and goes to the operator.
internal sealed record LoadResultRoots(string RepositoryRoot, IReadOnlyList<string> PackagesRoots, string DotnetRoot)
{
    // The roots through every link, as the paths are compared after theirs
    // are resolved. A root that does not resolve is the parent's own input
    // failing, never the result's: SY-SANDBOX.
    public LoadResultResolvedRoots Resolve()
    {
        string[] packages = [.. PackagesRoots.Select(root => ResolveOne(root, "packages root"))];
        return new(ResolveOne(RepositoryRoot, "repository root"), packages, ResolveOne(DotnetRoot, "dotnet root"));
    }

    private static string ResolveOne(string root, string what)
    {
        if (!Path.IsPathFullyQualified(root))
        {
            throw LoadResultRefusedException.Sandbox($"the {what} {ShownText.Neutralise(root)} is not an absolute path");
        }

        return PathHelper.ResolveFinal(Path.TrimEndingDirectorySeparator(root))
            ?? throw LoadResultRefusedException.Sandbox($"the {what} {ShownText.Neutralise(root)} cannot be resolved ({PathHelper.UnresolvableReason})");
    }
}
