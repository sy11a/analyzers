namespace Sy11a.Gate;

// #1404: the own-spelling rule for a path the gate uses by its spelling
// across sandboxes. The sandboxed code reaches the host's file system
// writable through --dev-bind / / wherever no tmpfs or read-only bind
// covers it, so a parent of such a path that lies outside every writable
// root may still be writable to it (/var/tmp/w/repo): the first sandbox
// swaps /var/tmp/w for a link to a directory that holds a <repo-basename>,
// and the next sandbox from the same plan binds - or the host's own use
// reaches - what the link names. A path whose real path is not its
// spelling, or cannot be resolved, or is not fully qualified, is refused,
// at plan time and before every later use. The refusal is the
// BuildSandboxException every caller reports as SY-SANDBOX.
//
// The rule lives here, in the lower layer, because both tools use it: the
// lint's build sandbox (the repository, the run directory, the packages
// root, the restore's throwaways: Sy11a.Lint.Check.BuildSandboxPlan,
// RestoreHomeBinds, BuildSandboxStage) and sy11a-arch's tool sandboxes
// (the run's packages folder, #1413, #1369 S3: ToolSandboxPlan; the host's
// packages root: ToolHostPackagesRoot; the repository's git directories,
// #1441: ToolGitDirectories).
public static class PathSpelling
{
    private const string DefaultRemedy = "run the gate from a repository and a TMPDIR reached without links";

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // `use` says how the caller uses the spelling, and `remedy` what the
    // user does about a link (#1409: the packages root names
    // NUGET_PACKAGES; #1413: the run's packages folder names
    // TMPDIR). An empty path (failed trust) is the plan's own skip
    // and is not judged here.
    public static void RequireResolvesAsOwnSpelling(string? path, string what, string use, string remedy = DefaultRemedy)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            throw new BuildSandboxException(
                $"{what} {path} is not a fully qualified path; {use}, and a relative spelling would be resolved against some other working directory, so the gate refuses it (decision 0009, #1404)");
        }

        string realPath = PathHelper.ResolveFinal(path)
            ?? throw new BuildSandboxException(
                $"{what} {path} cannot be resolved to a real path ({PathHelper.UnresolvableReason}); {use}, so the gate cannot prove it is where its spelling says (decision 0009, #1404)");
        if (ResolvesAsSpelled(path, realPath))
        {
            return;
        }

        throw new BuildSandboxException(
            $"{what} {path} resolves to {realPath}, not to its own spelling; {use}, and code in an earlier sandbox may have swapped a part of it for a link, so the next use would reach what the link names; {remedy} (decision 0009, #1404)");
    }

    // Whether a path's real path is its own spelling (normalised, without
    // a trailing separator).
    public static bool ResolvesAsSpelled(string path, string realPath)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(realPath);
        string spelled = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return string.Equals(Path.TrimEndingDirectorySeparator(realPath), spelled, PathComparison);
    }
}
