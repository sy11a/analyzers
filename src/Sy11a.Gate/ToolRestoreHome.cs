namespace Sy11a.Gate;

// #1369 (the S2 test round's MAJOR): the $HOME plan of ToolRestoreSandbox -
// the lint's restore shape (RestoreHome with per-run THROWAWAY binds, decision
// 0009 as amended 2026-10-28, #962), reduced to the paths the arch restore
// writes. The real $HOME stays read-only; a throwaway is an EMPTY per-run
// directory under `<run>/restore-home`, mounted writable over the real path
// and gone with the run (the caller deletes the run directory), so a cold
// home restores and nothing the restore writes there survives it:
//   - $HOME/.dotnet, ALWAYS: the CLI's first-run setup writes
//     `<sdk version>.dotnetFirstUseSentinel` (and its sibling sentinels) per
//     SDK version and throws `IOException: Read-only file system` when it
//     cannot. The lint's warmth test (any sentinel present) is not enough
//     here: after an SDK update the new version's sentinel is missing while
//     the old ones are there. Nothing under ~/.dotnet is an input of the
//     restore except an SDK installed there, which the read-only bind of the
//     trusted dotnet's real directory shows inside the throwaway (its mount
//     point is created in the throwaway below).
//   - $HOME/.nuget, when it is COLD - no ~/.nuget/NuGet/NuGet.Config, the
//     file NuGet creates when it first reads its settings. A warm one stays
//     the read-only real directory (NuGet only reads it). The restore
//     writes no package there: NUGET_PACKAGES names the run's own folder
//     (#1369 S3), and the host's packages root - ~/.nuget/packages by
//     default - is bound read-only by the plans and gets its mount point
//     inside the throwaway (below).
//   - $HOME/.local/share/NuGet gets none: the HTTP cache goes to the run
//     directory (NUGET_HTTP_CACHE_PATH), and NuGet's one other write there,
//     the migrations marker, swallows its own failure (NuGet.Common
//     MigrationRunner, SDK 11.0.100).
// A read-only root of the plan that IS the destination or contains it (a
// dotnet installed at ~/.dotnet itself) would cover the throwaway again, so
// that path gets none and stays the read-only real directory: there the SDK
// and its sentinels share one directory, and the restore works only once the
// SDK has run on the host (its own first run wrote the sentinel).
//
// Every refusal (SY-SANDBOX, BuildSandboxException) is decided BEFORE
// anything is created, so a refused plan leaves no mount point in the real
// $HOME and no throwaway tree behind:
//   - both paths, warm or cold, must not be links (as the lint's
//     RestoreHomeBinds validates its throwaway and warm paths, M-2): bwrap
//     would mount a throwaway where the link points, and a warm link would
//     let the restore write the link's target through the --dev-bind / /;
//     a throwaway destination that exists as anything but a directory is
//     refused too;
//   - a writable root of the plan that is a throwaway destination or lies
//     inside one: the throwaway, mounted after the writable stage, would
//     cover it, and the host would never see what the restore wrote there;
//   - a throwaway root that already exists (the lint's freshness guard): the
//     tree is created once per run, never reused over content another run,
//     or anything else, could have planted.
// Then, as in the lint, the destination's mount point is created EMPTY in
// the real $HOME when it is missing (bwrap resolves a bind's destination on
// the host and cannot create it inside the read-only $HOME); when a later
// creation of the same call fails, the mount points it created are removed
// again while still empty.
public static class ToolRestoreHome
{
    private const string DotnetDirectory = ".dotnet";
    private const string NuGetDirectory = ".nuget";
    private const string Reference = "(decision 0009, #962, #1369)";

    // `readOnlyPaths` are the plan's read-only roots other than $HOME: one
    // that lies under a throwaway destination gets its mount point created
    // inside the throwaway, so its read-only bind finds it; one that is or
    // contains the destination takes the throwaway's place (see above).
    // `writablePaths` are the plan's writable roots, refused when they are
    // or lie inside a throwaway destination.
    public static RestoreHome Prepare(string home, string runDirectory, IReadOnlyList<string> readOnlyPaths, IReadOnlyList<string> writablePaths)
        => Prepare(home, runDirectory, readOnlyPaths, writablePaths, ToolRestoreSandbox.SandboxSubject);

    // The same plan for another sandbox of the tool (ToolLoadSandbox):
    // `sandboxSubject` is the sandbox the refusals speak for.
    internal static RestoreHome Prepare(string home, string runDirectory, IReadOnlyList<string> readOnlyPaths, IReadOnlyList<string> writablePaths, string sandboxSubject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sandboxSubject);
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        ArgumentException.ThrowIfNullOrWhiteSpace(runDirectory);
        ArgumentNullException.ThrowIfNull(readOnlyPaths);
        ArgumentNullException.ThrowIfNull(writablePaths);
        string dotnet = Path.Combine(home, DotnetDirectory);
        string nuget = Path.Combine(home, NuGetDirectory);
        RequireNotALink(dotnet, sandboxSubject);
        RequireNotALink(nuget, sandboxSubject);

        List<string> relatives = [];
        if (!CoveredByReadOnly(dotnet, readOnlyPaths))
        {
            relatives.Add(DotnetDirectory);
        }

        if (!File.Exists(Path.Combine(nuget, "NuGet", "NuGet.Config")) && !CoveredByReadOnly(nuget, readOnlyPaths))
        {
            relatives.Add(NuGetDirectory);
        }

        if (relatives.Count is 0)
        {
            return new RestoreHome(home, ThrowawayBinds: []);
        }

        string throwawayRoot = Path.Combine(runDirectory, "restore-home");
        RequireRefusalsPassed(home, throwawayRoot, relatives, writablePaths, sandboxSubject);
        List<string> created = [];
        List<ThrowawayBind> binds = [];
        try
        {
            foreach (string relative in relatives)
            {
                binds.Add(Throwaway(new ThrowawayPlace(home, throwawayRoot, relative, sandboxSubject), readOnlyPaths, created));
            }
        }
        catch (BuildSandboxException)
        {
            RemoveCreatedMountPoints(created);
            throw;
        }

        return new RestoreHome(home, binds, ThrowawayRoot: throwawayRoot);
    }

    // A throwaway that failed part way: the mount points THIS call created
    // in the real $HOME are removed again, each only while it is still
    // empty (a non-recursive delete), so a refused plan leaves no empty
    // ~/.dotnet behind. The throwaway tree under the run directory goes
    // with the run.
    private static void RemoveCreatedMountPoints(List<string> created)
    {
        foreach (string destination in created)
        {
            try
            {
                Directory.Delete(destination, recursive: false);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static bool CoveredByReadOnly(string destination, IReadOnlyList<string> readOnlyPaths) =>
        readOnlyPaths.Any(path => PathHelper.PathsEqual(path, destination) || PathHelper.IsUnder(destination, path));

    // The refusals that depend on which throwaways the plan takes, all
    // before the first directory is created.
    private static void RequireRefusalsPassed(string home, string throwawayRoot, IReadOnlyList<string> relatives, IReadOnlyList<string> writablePaths, string sandboxSubject)
    {
        foreach (string relative in relatives)
        {
            string destination = Path.Combine(home, relative);
            if (File.Exists(destination))
            {
                throw new BuildSandboxException(
                    $"{sandboxSubject}'s throwaway destination {destination} exists but is not a directory {Reference}");
            }

            foreach (string writable in writablePaths)
            {
                if (PathHelper.PathsEqual(writable, destination) || PathHelper.IsUnder(writable, destination))
                {
                    throw new BuildSandboxException(
                        $"{sandboxSubject}'s writable root {writable} lies inside the throwaway destination {destination}; the throwaway would cover it and the host would never see what the restore wrote there {Reference}");
                }
            }
        }

        if (!Directory.Exists(throwawayRoot) && !File.Exists(throwawayRoot))
        {
            return;
        }

        throw new BuildSandboxException(
            $"{sandboxSubject}'s throwaway root {throwawayRoot} already exists; the throwaway tree is created once per run and dies with it {Reference}");
    }

    // A link at the path - a directory link, a file link or a dangling one.
    private static void RequireNotALink(string destination, string sandboxSubject)
    {
        if (new FileInfo(destination).LinkTarget is null)
        {
            return;
        }

        throw new BuildSandboxException(
            $"{sandboxSubject}'s home path {destination} is a link; bwrap would mount a throwaway where it points, and the restore could write its target {Reference}");
    }

    private static ThrowawayBind Throwaway(ThrowawayPlace place, IReadOnlyList<string> readOnlyPaths, List<string> created)
    {
        string destination = Path.Combine(place.Home, place.Relative);
        string source = Path.Combine(place.ThrowawayRoot, place.Relative);
        string sandboxSubject = place.SandboxSubject;
        try
        {
            if (!Directory.Exists(destination))
            {
                _ = Directory.CreateDirectory(destination);
                created.Add(destination);
            }

            _ = Directory.CreateDirectory(source);
            CreateNestedMountPoints(source, destination, readOnlyPaths);
            return new ThrowawayBind(source, destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BuildSandboxException(
                $"{sandboxSubject}'s throwaway for {destination} cannot be created: {ex.Message} {Reference}", ex);
        }
    }

    private static void CreateNestedMountPoints(string source, string destination, IReadOnlyList<string> readOnlyPaths)
    {
        foreach (string path in readOnlyPaths)
        {
            if (PathHelper.IsUnder(path, destination) && !PathHelper.PathsEqual(path, destination))
            {
                _ = Directory.CreateDirectory(Path.Combine(source, Path.GetRelativePath(destination, path)));
            }
        }
    }

    // Where one throwaway goes: the real $HOME, the run's throwaway root,
    // the path relative to both, and the sandbox the refusals speak for.
    private sealed record ThrowawayPlace(string Home, string ThrowawayRoot, string Relative, string SandboxSubject);
}
