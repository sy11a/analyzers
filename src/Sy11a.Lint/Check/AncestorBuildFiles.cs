using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// The walked-up build inputs the sandbox's tmpfs would hide (decision 0009):
// the sandbox mounts a closed tmpfs over /tmp and /run (#1465), and since
// #1473 over ~/.cache, ~/.ssh, ~/.gnupg and a TMPDIR under $HOME, and binds back
// only the gate's roots (repository, build working directory, run directory,
// trusted roots). MSBuild, NuGet, the SDK and the compiler also read files
// they find by walking up from the project directory to / — Directory.Build.props,
// nuget.config and their kin, plus architecture.yaml (Sy11a.Analyzers.targets
// finds it with GetPathOfFileAbove). When such a file sits above the bound roots and
// under a tmpfs mount, the sandboxed build silently loses it (for example a
// Directory.Build.props that references the policy package) while the gate's
// own scans outside the sandbox still see it.
//
// Collect finds those files and the sandbox plan binds them read-only one by
// one — never their directories — so a writable bind below stays writable. A
// file that appears only during the run is not visible in the sandbox; that
// is stated, not handled. Residual: an `Import` with an `Exists()` condition
// that points outside the bound roots and under a tmpfs mount is skipped
// silently inside the sandbox (decision 0009 residual).
internal static class AncestorBuildFiles
{
    // One place for every walked-up name, with who reads it. NuGet accepts
    // several casings of nuget.config; on a case-sensitive file system every
    // casing it accepts must be probed separately. SandboxBindValidator's
    // plausible-input rule reuses the list, so a re-bound file is accepted
    // only when the walk could have found it under the same name.
    internal static readonly string[] Names =
    [
        "Directory.Build.props", // MSBuild common props
        "Directory.Build.targets", // MSBuild common targets
        "Directory.Packages.props", // NuGet central package management
        "Directory.Build.rsp", // MSBuild response file
        "Directory.Solution.props", // MSBuild solution build
        "Directory.Solution.targets", // MSBuild solution build
        "architecture.yaml", // Sy11a.Analyzers.targets: GetPathOfFileAbove('architecture.yaml') (0005 R-035)
        "global.json", // the SDK resolver
        "nuget.config", // NuGet
        "NuGet.config", // NuGet, every casing it accepts on a case-sensitive file system
        "NuGet.Config", // NuGet
        ".editorconfig", // the compiler
        ".globalconfig", // the compiler's global analyzer config
    ];

    // The walked-up build inputs that only the sandbox's tmpfs mounts would
    // hide: for each start directory (full path) walk it and every parent up
    // to and including the file-system root, and keep every known name that
    // exists and lies under one of BuildSandboxArguments.ClosedMounts — a file
    // elsewhere is already visible in the sandbox (only the roots are bound
    // back, and the seed is the whole file system). Since #1473 the list
    // holds ~/.cache, ~/.ssh, ~/.gnupg and a TMPDIR under $HOME beside /tmp
    // and /run, so a file walked up there is bound back like one under /tmp
    // instead of lost silently. Deduplicated ordinally,
    // first-seen order, so the caller can append the result to an existing
    // bind list and dedup against it the same way. A directory that cannot be
    // inspected (IOException or UnauthorizedAccessException) is skipped and
    // the walk continues upwards. $HOME is the environment's
    // (HomeCredentialDirectories.HomeFromEnvironment), the one the plan's
    // RestoreHome resolves.
    public static IReadOnlyList<string> Collect(IEnumerable<string> startDirectories)
        => Collect(startDirectories, HomeCredentialDirectories.HomeFromEnvironment());

    // The same walk against the closed mounts of `home` (null: /tmp and
    // /run alone).
    internal static IReadOnlyList<string> Collect(IEnumerable<string> startDirectories, string? home)
    {
        ArgumentNullException.ThrowIfNull(startDirectories);

        IReadOnlyList<string> mounts = BuildSandboxArguments.ClosedMounts(home);
        List<string> result = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (string startDirectory in startDirectories)
        {
            string? directory = startDirectory;
            while (!string.IsNullOrEmpty(directory))
            {
                string current = directory;
                try
                {
                    AddFilesUnderTmpfs(current, mounts, seen, result);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip this directory, keep walking upwards.
                }

                directory = ParentOf(current);
            }
        }

        return result;
    }

    // A directory that cannot be resolved ends its walk: without its parent
    // there is no further up to go.
    private static string? ParentOf(string directory)
    {
        try
        {
            return Directory.GetParent(directory)?.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void AddFilesUnderTmpfs(string directory, IReadOnlyList<string> mounts, HashSet<string> seen, List<string> result)
    {
        foreach (string name in Names)
        {
            string path = Path.Combine(directory, name);
            if (File.Exists(path) && UnderTmpfsMount(path, mounts))
            {
                _ = FirstWinsPaths.Add(path, seen, result);
            }
        }
    }

    // Equal to the mount, or starting with mount + "/", ordinal — the shape
    // bwrap itself would consider "under" the tmpfs mount.
    private static bool UnderTmpfsMount(string path, IReadOnlyList<string> mounts)
    {
        foreach (string mount in mounts)
        {
            if (string.Equals(path, mount, StringComparison.Ordinal)
                || path.StartsWith(mount + "/", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
