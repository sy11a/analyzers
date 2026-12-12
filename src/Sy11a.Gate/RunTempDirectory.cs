namespace Sy11a.Gate;

// The directory a run's own temp root is created under, and the spelling
// checks of the TMPDIR it came from (#1379 for the lint's check mode, moved
// here for profile mode and the --affected reads, #1388). A temp root is no
// mount point: when the host reads it through a link that a writable sandbox
// root holds, sandboxed repository code can repoint the link (or swap the
// directory) and plant a forged run tree at the same spelling (decision
// 0009, the TMPDIR amendment of 2026-10-29). So the root is created under the
// RESOLVED TMPDIR, the host never reads its run tree through a link, and the
// callers refuse a TMPDIR whose spelling, or a link it resolves through, lies
// at or under such a root. Each caller names its own writable roots and its
// own issue in the refusal (`outsideWhat`, `cite`).
//
// #1422: the resolved TMPDIR must also lie at or under /tmp or the real
// $HOME, the two areas where no concurrent gate run's tree is open to this
// run's sandboxes: under /tmp each sandbox mounts a tmpfs of its own over
// it, and $HOME is read-only in every gate sandbox (since #1473 a TMPDIR
// under $HOME is closed by a tmpfs too, so TMPDIR may not be $HOME itself). Anywhere else (/var/tmp,
// say) another run's tree stays writable through --dev-bind / /, and its
// sandboxed repository code could rewrite this run's tree while it is live -
// a false green across concurrent runs. Such a TMPDIR is refused, fail
// closed, before anything of the repository runs (SY-SANDBOX, exit 2), on
// the platform where the build sandbox runs (Linux; elsewhere nothing is
// sandboxed and nothing is refused): by
// the lint's check and bump commands, by the --affected reads and profile
// mode (AffectedTempRoot), and by sy11a-arch's run directory
// (ToolSandboxPlan.CreateRunDirectory).
internal static class RunTempDirectory
{
    // The system temp directory every gate sandbox mounts its own tmpfs on.
    private const string SystemTempDirectory = "/tmp";

    // The directory the run's temp root goes under: the host TMPDIR with
    // every link resolved. A spelling with a `.` or `..` segment (or a
    // backslash on Unix) is refused before the resolution (PathHelper
    // .ResolveFinal collapses a `..` lexically over a link, so its result
    // would not be the kernel's), and so is a TMPDIR that is not fully
    // qualified (a relative one names a different place in every working
    // directory, and the lexical comparisons leave it as spelled) or cannot
    // be resolved, and so is a resolved one outside /tmp and the real $HOME
    // (#1422, OutsideClosedAreasRefusal). Returns the refusal, or null with
    // the resolved directory set.
    internal static string? Resolve(string spelledTempDirectory, string outsideWhat, string cite, out string resolvedTempDirectory)
        => Resolve(spelledTempDirectory, outsideWhat, cite, out resolvedTempDirectory, out _);

    // The same resolution, with the links it followed
    // (PathHelper.ResolveFinalRecordingLinks), so a caller that checks them
    // against a writable root reads the one walk the directory came from.
    internal static string? Resolve(string spelledTempDirectory, string outsideWhat, string cite, out string resolvedTempDirectory, out IReadOnlyList<string> linkHops)
    {
        ArgumentNullException.ThrowIfNull(spelledTempDirectory);
        resolvedTempDirectory = string.Empty;
        List<string> hops = [];
        linkHops = hops;
        if (!Path.IsPathFullyQualified(spelledTempDirectory))
        {
            return $"the temp directory {spelledTempDirectory} (TMPDIR) is not an absolute path; the gate does not create its own run tree under a spelling whose place depends on the working directory, so it refuses the run; set TMPDIR to a plain absolute directory outside {outsideWhat} ({cite})";
        }

        if (PathHelper.TryFindUntrustedSpelling(spelledTempDirectory, out UntrustedSpelling reason))
        {
            return $"the temp directory {spelledTempDirectory} (TMPDIR) {PathHelper.DescribeUntrustedSpelling(reason)}; the gate does not create its own run tree under a spelling it cannot resolve the way the kernel does, so it refuses the run; set TMPDIR to a plain absolute directory outside {outsideWhat} ({cite})";
        }

        if (PathHelper.ResolveFinalRecordingLinks(spelledTempDirectory, hops) is not { Length: > 0 } resolved)
        {
            return $"the temp directory {spelledTempDirectory} (TMPDIR) cannot be resolved ({PathHelper.UnresolvableReason}); the gate does not know where its own run tree would live, so it refuses the run; set TMPDIR to a directory outside {outsideWhat} ({cite})";
        }

        if (OutsideClosedAreasRefusal(spelledTempDirectory, resolved, cite) is { } outsideRefusal)
        {
            return outsideRefusal;
        }

        resolvedTempDirectory = resolved;
        return null;
    }

    // #1422: the refusal of a resolved TMPDIR that is neither at or under
    // the real /tmp nor at or under the real $HOME; null when it is. Both
    // areas are compared by their real paths only: the resolved TMPDIR holds
    // no link, so it can never lie under a spelling that passes through one.
    // An area that cannot be resolved, or resolves to a file system root
    // (which would cover every path), closes nothing and admits nothing -
    // fail closed. Since #1473 a TMPDIR equal to $HOME itself is refused
    // (TMPDIR under $HOME is closed whole by a tmpfs in every gate sandbox,
    // BuildSandboxArguments.ClosedMounts, and a tmpfs over $HOME would hide
    // the read-only $HOME); by the real paths of both, like the areas.
    private static string? OutsideClosedAreasRefusal(string spelledTempDirectory, string resolvedTempDirectory, string cite)
    {
        if (SandboxHomeTmpfs.TempDirectoryIsHome(resolvedTempDirectory, Environment.GetEnvironmentVariable("HOME")))
        {
            return SandboxHomeTmpfs.TempDirectoryIsHomeRefusal;
        }

        if (AtOrUnderArea(resolvedTempDirectory, SystemTempDirectory)
            || (Environment.GetEnvironmentVariable("HOME") is { } home && Path.IsPathFullyQualified(home) && AtOrUnderArea(resolvedTempDirectory, home)))
        {
            return null;
        }

        return $"the temp directory {spelledTempDirectory} (TMPDIR) resolves to {resolvedTempDirectory}, which lies neither at or under /tmp nor at or under $HOME; a concurrent gate run's tree there stays writable from this run's sandboxes through --dev-bind / / (under /tmp each sandbox's own tmpfs hides it, under $HOME every gate sandbox keeps it read-only), so its repository code could rewrite this run's tree while it is live, and the gate refuses the run; set TMPDIR to /tmp or a folder under $HOME ({cite}, #1422)";
    }

    // Whether the resolved directory equals or lies under the area's real
    // path; false when the area cannot be resolved or is a file system root.
    private static bool AtOrUnderArea(string resolvedDirectory, string area)
    {
        return PathHelper.ResolveFinal(area) is { Length: > 0 } realArea
            && !string.Equals(Path.GetPathRoot(realArea), realArea, StringComparison.Ordinal)
            && SandboxHomeGuards.EqualsOrUnder(resolvedDirectory, realArea);
    }

    // Per platform: on the sandboxed platform the resolved TMPDIR (Resolve,
    // with its refusals); on a platform without the build sandbox
    // (BuildSandboxProbe.IsSupportedPlatform false) the spelled TMPDIR as
    // before #1379, no new refusal - the restore and the build run
    // unsandboxed there, so no writable bind can repoint a link on it.
    internal static string? ForRun(string spelledTempDirectory, string outsideWhat, string cite, out string tempDirectory)
    {
        if (BuildSandboxProbe.IsSupportedPlatform)
        {
            return Resolve(spelledTempDirectory, outsideWhat, cite, out tempDirectory);
        }

        tempDirectory = spelledTempDirectory;
        return null;
    }

    // A fresh run temp root `<prefix><guid>` under the directory, private by
    // construction (the gate's user alone on Unix).
    internal static string CreateUnder(string tempDirectory, string prefix)
    {
        ArgumentException.ThrowIfNullOrEmpty(tempDirectory);
        ArgumentNullException.ThrowIfNull(prefix);
        string tempRoot = Path.Combine(tempDirectory, prefix + Guid.NewGuid().ToString("N"));
        _ = OperatingSystem.IsWindows()
            ? Directory.CreateDirectory(tempRoot)
            : Directory.CreateDirectory(tempRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return tempRoot;
    }

    // Whether the spelled TMPDIR equals or lies under a writable root, by
    // the root's spelling or its real path: a link on that spelling could be
    // repointed from inside the sandbox.
    internal static bool SpelledAtOrUnder(string spelledTempDirectory, string root, string realRoot)
    {
        return !string.IsNullOrEmpty(spelledTempDirectory)
            && (SandboxHomeGuards.EqualsOrUnder(spelledTempDirectory, root) || SandboxHomeGuards.EqualsOrUnder(spelledTempDirectory, realRoot));
    }

    // The first link the TMPDIR resolution passed through
    // (PathHelper.ResolveFinalRecordingLinks) that is or lies under a
    // writable root, by the root's spelling or its real path; null when none
    // does. Inside a writable root, sandboxed code could repoint it, and the
    // next run's TMPDIR would land on a forged tree even though neither end
    // names the root.
    internal static string? LinkHopAtOrUnder(IEnumerable<string> linkHops, string root, string realRoot)
    {
        ArgumentNullException.ThrowIfNull(linkHops);
        return linkHops.FirstOrDefault(hop => SandboxHomeGuards.EqualsOrUnder(hop, root) || SandboxHomeGuards.EqualsOrUnder(hop, realRoot));
    }
}
