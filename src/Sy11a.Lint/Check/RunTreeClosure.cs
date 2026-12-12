using Sy11a.Gate;

namespace Sy11a.Lint.Check;

// #1417: what the restore and the build plans close and pin of the gate's run
// tree (BuildSandbox.ClosedRoots, BuildSandbox.PinnedRoots).
//
// The run's temp root holds the gate's own tree - the inject props, the
// house rules, the profile's policy copies, the targets copy, the restore's
// throwaways (its packages among them) and the run directory. The sandboxes
// bind its parts one by one, but the root itself is reachable through
// --dev-bind / / wherever no other mount covers it. Under /tmp (and
// /run, #1465) the closed tmpfs hides it, under the read-only $HOME it is
// read-only; anywhere else (a TMPDIR such as /var/tmp) it was WRITABLE as a
// whole: repository code in the restore could hard-link a gate-verified file
// (a package of the .nuget throwaway, an inject or house-rules copy) to a
// path it writes later - the closure check hashed the genuine file and the
// build wrote through the link under the read-only bind - and the first
// build could rename the tree and plant another one for the build retry.
// #1473: under the read-only $HOME the root was not closed either: the bind
// stops writes, not connect() to the .NET diagnostics sockets or open() of
// the debugger FIFOs the host's own builds keep in a TMPDIR there (local-ci's
// ~/.cache/sy11a-ci/tmp), nor the read of a sibling run's tree. Under
// ~/.cache, ~/.ssh or ~/.gnupg the sandbox's home tmpfs hides it now
// (BuildSandboxArguments.ClosedMounts); elsewhere under $HOME the closed
// root is the run's resolved TMPDIR as a whole (ClosedRootOf), so its
// sockets, FIFOs and sibling trees are hidden as under /tmp. A root under
// $HOME needs no pin: the folders above it are read-only in the sandbox.
// So such a root is closed with a tmpfs of its own (the argument builder's
// ClosedRootsTmpfs): the sandbox then sees what the plan binds from the run
// tree and nothing else, exactly the TMPDIR-under-/tmp shape - every bind a
// mount of its own (a hard link across two mounts is EXDEV) and every mount
// point fixed (a rename of one is EBUSY). The probes of #1417 (bwrap 0.11.0)
// measured both, and that the binds under the tmpfs keep their host
// sources.
//
// What a tmpfs cannot stop is the rename of a directory ABOVE the root that
// the user owns: the mount moves with it, and a tree planted at the old
// spelling is a real directory that passes the spelling checks (#1404,
// #1415). So the closed roots are pinned by device and inode
// (SandboxRootPin), and so is a packages root outside the read-only $HOME,
// which both plans bind by its spelling (writable in the restore, read-only
// in the build) and the closure check hashes: BuildProcess compares the
// pins before every sandbox starts and after it ends, so a moved root is
// refused (SY-SANDBOX) before the closure check, the build retry's reset,
// the restore retry or the next graph read reads or binds anything of a
// planted tree. Roots under /tmp, /run or the read-only $HOME need no
// pin: the sandbox never reaches their directories writable, nor the
// directories above them (a closed root under $HOME, #1473, is not pinned).
//
// #1421: the same holds for the two read-only roots both plans bind by
// their spelling that hold the gate's trusted inputs - the SDK
// (Trust.NetCoreRoot, the trusted dotnet and the compiler inside it) and
// the tool's own directory (AppContext.BaseDirectory, the logger and the
// targets the gate loads; not bound under --self-policy). Outside the
// read-only $HOME, under a parent the user owns (a self-hosted runner's
// /opt/hostedtoolcache/dotnet), the first build could move that parent
// and plant another SDK or tool tree at the spelling, and the build retry
// would bind and run it (the bwrap probe of #1417's review). So they are
// pinned too, beside the packages root, under the same rule.
//
// The candidates are the run's temp root (TrustRoots.RunTempRoot, which
// holds the graph reads' trees as well) and the temp root the plan was
// handed (a graph read hands a directory under the run's own); a candidate
// under another one is closed with it. A candidate that is, or lies under,
// a writable path of the plan is neither closed nor pinned here: a writable
// bind there would cover the tmpfs, and that placement is refused before
// any plan is made (RunTempRootPlacement, #1379).
//
// #1447: the profile workspace joins the plans here too (WorkspaceReadOnly,
// WithWorkspacePin; the rule is ProfileWorkspaceBind's): bound read-only by
// its real path where the sandbox could reach it writable, and pinned by
// its spelling, so a run cannot rewrite or replant the manifest, gate.json
// or the verdicts the next run judges by.
internal static class RunTreeClosure
{
    private const string TempRootWhat = "the run's temp root";

    private const string TempRootRemedy = "set TMPDIR to a directory under /tmp or the read-only $HOME, where the sandbox cannot move the gate's run tree (#1417)";

    private const string PackagesRootWhat = "the packages root";

    private const string PackagesRootRemedy = "point NUGET_PACKAGES at a folder under the read-only $HOME, or under directories the sandboxed code cannot rename (#1417)";

    private const string SdkRootWhat = "the SDK root";

    private const string SdkRootRemedy = "install the SDK under the read-only $HOME, or under directories the sandboxed code cannot rename (#1421)";

    private const string ToolDirectoryWhat = "the tool directory";

    private const string ToolDirectoryRemedy = "install the tool under the read-only $HOME, or under directories the sandboxed code cannot rename (#1421)";

    // The closed roots and the pins of one plan; null lists when there is
    // nothing to close or pin, so a plan without either keeps its value.
    internal static (IReadOnlyList<string>? Roots, IReadOnlyList<SandboxRootPin>? Pins) For(BuildRequest request, RestoreHome? home, IReadOnlyList<string> writablePaths)
    {
        List<string> candidates = Candidates(request);
        string? closedTempDirectory = home is null ? null : SandboxHomeTmpfs.ClosedTempDirectory(home.Home);
        List<string> roots = [.. candidates.Where(root => NeedsClosing(root, home, writablePaths)).Select(root => ClosedRootOf(root, closedTempDirectory)).Distinct(StringComparer.Ordinal)];
        List<SandboxRootPin> pins = [.. roots.Where(root => !UnderHome(root, home)).Select(root => SandboxRootPin.Take(root, TempRootWhat, TempRootRemedy))];
        if (PackagesRootToPin(request, home, candidates) is { } packagesRoot)
        {
            pins.Add(SandboxRootPin.Take(packagesRoot, PackagesRootWhat, PackagesRootRemedy));
        }

        if (InstalledRootPin(request.Trust.NetCoreRoot, SdkRootWhat, SdkRootRemedy, home, candidates) is { } sdkPin)
        {
            pins.Add(sdkPin);
        }

        if (!request.SelfPolicy && InstalledRootPin(AppContext.BaseDirectory, ToolDirectoryWhat, ToolDirectoryRemedy, home, candidates) is { } toolPin)
        {
            pins.Add(toolPin);
        }

        return (roots.Count is 0 ? null : roots, pins.Count is 0 ? null : pins);
    }

    // #1447: the profile workspace's read-only bind in one plan
    // (ProfileWorkspaceBind), judged against the roots the plan can bind
    // writable - the repository, the build working directory, the run
    // directory, the packages root (the restore's, outside $HOME) - and the
    // temp root that holds the run tree: a workspace that is or contains
    // one, or lies inside one, is refused. Empty outside profile mode (a
    // null Workspace) and for a workspace the read-only $HOME or a closed
    // tmpfs already covers.
    internal static IReadOnlyList<string> WorkspaceReadOnly(BuildRequest request, string runDir, RestoreHome? home, string sandboxSubject) => WorkspaceClosure(request, runDir, home, sandboxSubject).ReadOnly;

    // The closed roots and pins of one plan (For) with the workspace's pin
    // added (#1447); a null pin list when there are none, so a plan without
    // either keeps its value. `runDir` and `sandboxSubject` are the plan's.
    internal static (IReadOnlyList<string>? Roots, IReadOnlyList<SandboxRootPin>? Pins) ForPlan(BuildRequest request, string runDir, RestoreHome? home, IReadOnlyList<string> writablePaths, string sandboxSubject)
    {
        (IReadOnlyList<string>? roots, IReadOnlyList<SandboxRootPin>? pins) = For(request, home, writablePaths);
        return (roots, WithWorkspacePin(pins, request, runDir, home, sandboxSubject));
    }

    private static IReadOnlyList<SandboxRootPin>? WithWorkspacePin(IReadOnlyList<SandboxRootPin>? pins, BuildRequest request, string runDir, RestoreHome? home, string sandboxSubject)
    {
        IReadOnlyList<SandboxRootPin> workspacePins = WorkspaceClosure(request, runDir, home, sandboxSubject).Pins;
        if (workspacePins.Count is 0)
        {
            return pins;
        }

        if (pins is null)
        {
            return workspacePins;
        }

        return [.. pins, .. workspacePins];
    }

    // The real $HOME the decision skips: the plan's, or - for a plan made
    // before the run's $HOME was prepared - the host's (SandboxHomeGuards),
    // so a workspace under it is never walked as if it lay outside.
    private static ToolClosedPaths WorkspaceClosure(BuildRequest request, string runDir, RestoreHome? home, string sandboxSubject)
    {
        string? realHome = request.Workspace is null ? null : home?.Home ?? SandboxHomeGuards.ResolveHome();
        return ProfileWorkspaceBind.Close(
            request.Workspace,
            realHome,
            [request.RepositoryRoot, request.BuildWorkingDirectory, runDir, request.Trust.PackagesRoot, request.TempRoot],
            sandboxSubject);
    }

    // The run's temp root first, then the handed one, each once; a
    // candidate under another one is covered by it.
    private static List<string> Candidates(BuildRequest request)
    {
        List<string> spelled = [];
        foreach (string? root in new[] { request.Trust.RunTempRoot, request.TempRoot })
        {
            if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root))
            {
                continue;
            }

            string canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (!spelled.Contains(canonical, StringComparer.Ordinal))
            {
                spelled.Add(canonical);
            }
        }

        return [.. spelled.Where(root => !spelled.Exists(other => !string.Equals(other, root, StringComparison.Ordinal) && BuildSandboxPlan.PathEqualsOrUnder(root, other)))];
    }

    // Open: no tmpfs of the sandbox and no writable path of the plan covers
    // the root (see the class comment). Since #1473 the read-only $HOME no
    // longer counts as a cover: it stops writes, not connect() to the
    // sockets or open() of the FIFOs the host's .NET processes keep in a
    // TMPDIR there, nor the read of a sibling run's tree. The tmpfs list is
    // the sandbox's own (BuildSandboxArguments.ClosedMounts) without the
    // closed TMPDIR itself, which is what this decides.
    private static bool NeedsClosing(string root, RestoreHome? home, IReadOnlyList<string> writablePaths)
    {
        return !UnderTmpfs(root, home)
            && !writablePaths.Any(writable => BuildSandboxPlan.PathEqualsOrUnder(root, writable));
    }

    // #1473: what the sandbox closes for an open root - the run's resolved
    // TMPDIR when the root lies under it there (SandboxHomeTmpfs
    // .ClosedTempDirectory: under $HOME, outside the home tmpfs), so every
    // socket, FIFO and sibling run tree in it is hidden as under /tmp; the
    // root itself otherwise (a TMPDIR such as /var/tmp, #1417, or a temp
    // root the plan was handed outside the TMPDIR).
    private static string ClosedRootOf(string root, string? closedTempDirectory)
    {
        return closedTempDirectory is not null && BuildSandboxPlan.PathEqualsOrUnder(root, closedTempDirectory)
            ? closedTempDirectory
            : root;
    }

    private static bool UnderTmpfs(string path, RestoreHome? home)
    {
        string? closedTempDirectory = home is null ? null : SandboxHomeTmpfs.ClosedTempDirectory(home.Home);
        return BuildSandboxArguments.ClosedMounts(home?.Home)
            .Any(mount => !string.Equals(mount, closedTempDirectory, StringComparison.Ordinal)
                && BuildSandboxPlan.PathEqualsOrUnder(path, mount));
    }

    // Under the read-only $HOME: a closed root there needs no pin, the
    // sandbox cannot rename the folders above it (#1473, the class comment).
    // $HOME by its spelling and its real path (SandboxHomeTmpfs.HomeSpellings,
    // PR #1484 review minor 2): the closed TMPDIR comes resolved, and a home
    // reached through a linked parent (/home -> /var/home) is spelled the
    // other way.
    private static bool UnderHome(string path, RestoreHome? home) =>
        home is not null && SandboxHomeTmpfs.HomeSpellings(home.Home).Any(spelling => BuildSandboxPlan.PathEqualsOrUnder(path, spelling));

    // Hidden or read-only in the sandbox: under one of its tmpfs (the
    // closed TMPDIR included) or under the read-only $HOME.
    private static bool UnderClosedMount(string path, RestoreHome? home)
    {
        return BuildSandboxArguments.ClosedMounts(home?.Home).Any(mount => BuildSandboxPlan.PathEqualsOrUnder(path, mount))
            || UnderHome(path, home);
    }

    // The packages root the plans bind by its own spelling outside the
    // read-only $HOME - only a plan with a $HOME (the restore's, the
    // build's and the graph read's always carry one; the probe and the
    // sandbox decision's plan bind nothing of the run). A root inside a
    // temp-root candidate (the .nuget throwaway as the effective root) is
    // the run tree's own, closed or covered with it.
    private static string? PackagesRootToPin(BuildRequest request, RestoreHome? home, List<string> candidates) =>
        ReadOnlyRootToPin(request.Trust.PackagesRoot, home, candidates);

    // The pin of the SDK root or the tool directory (#1421). One that is
    // not there at all - no directory, file or link at the spelling, the
    // lstat's ENOENT - binds nothing to pin: the argument builder refuses
    // a missing read-only root before any sandbox of the plan starts
    // (BuildSandboxArguments, fail closed), and the plan is made after
    // every earlier sandbox ended, so no tree planted later reaches a bind
    // unpinned. A spelling the gate cannot read (EACCES on a parent,
    // ENAMETOOLONG, a host where the read cannot run) is refused here,
    // naming the root and the reason (ComponentLinkRead: FileInfo read
    // such a spelling as missing). Anything else is pinned, and the pin
    // refuses what is no directory (a dangling link).
    private static SandboxRootPin? InstalledRootPin(string? root, string what, string remedy, RestoreHome? home, List<string> candidates)
    {
        if (ReadOnlyRootToPin(root, home, candidates) is not { } spelled)
        {
            return null;
        }

        (_, bool missing, string? unreadable) = ComponentLinkRead.Read(spelled);
        if (unreadable is { } reason)
        {
            throw new BuildSandboxException(
                $"{what} {spelled} cannot be inspected ({reason}); the sandbox binds it read-only by its spelling, and the gate cannot pin a directory it cannot read, nor tell it is missing; {remedy} (decision 0009, #1421)");
        }

        return missing ? null : SandboxRootPin.Take(spelled, what, remedy);
    }

    // One root the plans bind by its own spelling outside the read-only
    // $HOME, the closed tmpfs and the run tree - the packages root, the SDK
    // root, the tool directory - in the canonical spelling the pin names;
    // null when there is nothing to pin (see PackagesRootToPin).
    private static string? ReadOnlyRootToPin(string? root, RestoreHome? home, List<string> candidates)
    {
        if (home is null
            || root is not { Length: > 0 } spelled
            || !Path.IsPathFullyQualified(spelled)
            || UnderClosedMount(spelled, home)
            || candidates.Exists(candidate => BuildSandboxPlan.PathEqualsOrUnder(spelled, candidate)))
        {
            return null;
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(spelled));
    }
}
