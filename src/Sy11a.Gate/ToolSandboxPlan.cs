namespace Sy11a.Gate;

// #1369: what the two sandbox plans of sy11a-arch share - the restore's
// (ToolRestoreSandbox, S2) and the workspace load's (ToolLoadSandbox, S2b).
// Both take the same inputs and refuse the same paths with the same words,
// each in its own subject ("the restore sandbox", "the load sandbox"), and
// both refuse BEFORE anything is created:
//   - the real $HOME (SandboxHomeGuards.ResolveHome: set, absolute, a real
//     directory, not a link, not a file system root);
//   - the repository, the run directory and the run's packages folder
//     (ToolPackages.RunFolder, #1369 S3), none of which may be $HOME or
//     contain it (SandboxHomeGuards, M-1) - in the restore all three are
//     writable; in the load the packages folder is read-only, and the same
//     refusal keeps the plans one shape;
//   - a read-only root that does not resolve through its links, or that is a
//     file system root (a read-only bind of / would close the repository and
//     the run directory too): the trusted dotnet's directory in both plans,
//     the tool directory in both since #1369 S3-2 (ToolDirectory).
//   - a run's packages folder that does not resolve as its own spelling
//     (#1413, PathSpelling): a link above it would carry its bind into the
//     tree the link names. Its pin (PackagesPins) holds it to the
//     directory the plan checked.
// The host packages root (ToolPackages.HostRoot, NuGet's fallback folder)
// is judged by each plan through ToolHostPackagesRoot.ReadOnlyPaths.
// The run directory itself is created here too (CreateRunDirectory), so a
// temp folder that cannot hold it is a named SY-SANDBOX refusal (#1384),
// not an unhandled IOException. On the sandboxed platform it goes under the
// RESOLVED TMPDIR (RunTempDirectory.Resolve), with the lint's refusals: a
// TMPDIR that is relative, spelled with `.`/`..`, unresolvable, or that
// resolves outside /tmp and the real $HOME, where a concurrent run's
// sandboxes could write this run's directory through --dev-bind / /
// (#1422). Elsewhere it goes under the spelled TMPDIR, as before.
public static class ToolSandboxPlan
{
    // How the refusals name the run's packages folder (#1369 S3).
    private const string RunFolderWhat = "the run's packages folder";

    // A per-run directory under the resolved temp folder, created by the
    // caller before its plan and removed after the sandboxed step. A TMPDIR
    // RunTempDirectory.Resolve refuses (#1422), and a temp folder that is
    // missing, not a directory, read-only or full, is a
    // BuildSandboxException naming it (#1384). On a platform without the
    // build sandbox (BuildSandboxProbe.IsSupportedPlatform false) the load
    // child runs unsandboxed, so the directory goes under the spelled TMPDIR
    // as before #1422, with no new refusal - the same platform gate as the
    // lint's RunTempDirectory.ForRun; refusing there would fail every load
    // on macOS and Windows. `sandboxes` names the tool's sandboxes in the
    // TMPDIR refusals (#1519, ToolPackages.Sandboxes), the arch's words when
    // not given.
    public static DirectoryInfo CreateRunDirectory(string prefix, string sandboxes = ToolPackages.ArchSandboxes) => CreateRunDirectory(prefix, "the run directory", consequence: string.Empty, sandboxes);

    // The same for another per-run folder of the tool (#1369 S3: the run's
    // packages folder, ToolPackages.ForRun): `folder` names it in the
    // refusals, and `consequence` (empty, or starting with "; ") says what
    // its absence stops.
    internal static DirectoryInfo CreateRunDirectory(string prefix, string folder, string consequence, string sandboxes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(consequence);
        ArgumentException.ThrowIfNullOrWhiteSpace(sandboxes);
        RunFolderWords words = new(folder, consequence);
        if (!BuildSandboxProbe.IsSupportedPlatform)
        {
            return CreateOrRefuse(Path.GetTempPath(), () => Directory.CreateTempSubdirectory(prefix), words);
        }

        // Arch checks no writable root against the TMPDIR; the words name
        // where a run's temp folder belongs, not a check that ran.
        if (RunTempDirectory.Resolve(Path.GetTempPath(), $"the folders {sandboxes} bind writable", "decision 0009", out string tempDirectory) is { } refusal)
        {
            throw new BuildSandboxException(refusal);
        }

        // CreateUnder makes missing parents, where CreateTempSubdirectory
        // did not: a temp folder that is missing stays a refusal (#1384),
        // not a folder the gate creates.
        if (!Directory.Exists(tempDirectory))
        {
            throw new BuildSandboxException(MissingTempFolder(words.Folder, tempDirectory, words.Consequence));
        }

        return CreateOrRefuse(tempDirectory, () => new DirectoryInfo(RunTempDirectory.CreateUnder(tempDirectory, prefix)), words);
    }

    // #1384 for a caller that creates its folder elsewhere (sy11a-test's
    // temp root, through AffectedTempRoot.TryCreateOutside, whose
    // RunTempDirectory.CreateUnder would create a missing TMPDIR and leave
    // it behind, #1369 S4-1b): on the sandboxed platform, the refusal of a
    // resolved TMPDIR that does not exist or is not a directory, in
    // CreateRunDirectory's words, naming `folder`; null when it exists, off
    // that platform, and when the TMPDIR itself is refused (the caller's own
    // resolution reports that, with its words). Nothing is created.
    public static string? MissingTempFolderRefusal(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        if (!BuildSandboxProbe.IsSupportedPlatform
            || RunTempDirectory.Resolve(Path.GetTempPath(), "the repository", "decision 0009", out string tempDirectory) is not null
            || Directory.Exists(tempDirectory))
        {
            return null;
        }

        return MissingTempFolder(folder, tempDirectory, consequence: string.Empty);
    }

    private static string MissingTempFolder(string folder, string tempDirectory, string consequence) =>
        $"{folder} cannot be created in the temp folder {tempDirectory}: it does not exist or is not a directory{consequence} (decision 0009, #1384)";

    // The run directory from `create`, or the #1384 refusal naming the temp
    // folder it was to go under.
    private static DirectoryInfo CreateOrRefuse(string tempDirectory, Func<DirectoryInfo> create, RunFolderWords words)
    {
        try
        {
            return create();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BuildSandboxException(
                $"{words.Folder} cannot be created in the temp folder {tempDirectory}: {ex.Message}{words.Consequence} (decision 0009, #1384)", ex);
        }
    }

    // The checked, normalised roots of one plan; nothing is created.
    internal static ToolSandboxRoots Resolve(string bubblewrapPath, string repositoryRoot, string runDirectory, string dotnetPath, ToolPackages packages, string sandboxSubject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bubblewrapPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(runDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(dotnetPath);
        ArgumentNullException.ThrowIfNull(packages);

        RestoreHome realHome = new(SandboxHomeGuards.ResolveHome(), ThrowawayBinds: []);
        string repository = Normalised(repositoryRoot);
        string run = Normalised(runDirectory);
        string runFolder = Normalised(packages.RunFolder);
        SandboxHomeGuards.RequireNotCoveringHome(repository, "the repository", realHome, sandboxSubject);
        SandboxHomeGuards.RequireNotCoveringHome(run, "the run directory", realHome, sandboxSubject);
        SandboxHomeGuards.RequireNotCoveringHome(runFolder, RunFolderWhat, realHome, sandboxSubject);
        RequireRunFolderAsSpelled(runFolder, sandboxSubject);
        string? dotnetDirectory = Path.GetDirectoryName(Path.GetFullPath(dotnetPath));
        string sdk = RealReadOnlyRoot(dotnetDirectory, dotnetPath, new ReadOnlyRootWords("the trusted dotnet's directory", "the SDK"), sandboxSubject);
        return new ToolSandboxRoots(realHome.Home, repository, run, runFolder, sdk, packages.HostRoot, packages.Sandboxes);
    }

    // #1413: the run's packages folder resolves as its own spelling, at the
    // plan of every sandbox that binds it (the restore of each target and
    // the load after them): a directory above it that is swapped for a link
    // - by repository code in an earlier sandbox, through --dev-bind / /,
    // where the temp folder lies outside the read-only $HOME - would carry
    // the writable bind of the restore into whatever tree the link names.
    // Its pin (PackagesPins) then holds the identity the check saw from the
    // plan to the end of the sandbox.
    private static void RequireRunFolderAsSpelled(string runFolder, string sandboxSubject) =>
        PathSpelling.RequireResolvesAsOwnSpelling(runFolder, RunFolderWhat, $"{sandboxSubject} binds it by its spelling, and so does the next sandbox of the tool", "point TMPDIR at a folder reached without links");

    // #1473: the closed root of both plans - the resolved TMPDIR the run
    // directory went under, when it lies under the real $HOME outside the
    // home tmpfs (SandboxHomeTmpfs.ClosedTempDirectory), as the lint's plans
    // close it (Sy11a.Lint.Check.RunTreeClosure): the read-only $HOME bind
    // leaves the host's .NET diagnostics sockets, FIFOs and the sibling run
    // directories there reachable. Null otherwise (/tmp and ~/.cache are
    // closed by the sandbox's own tmpfs already).
    internal static IReadOnlyList<string>? ClosedRoots(string home) =>
        SandboxHomeTmpfs.ClosedTempDirectory(home) is { } temp ? [temp] : null;

    // The BuildSandbox of both plans, once every refusal has passed and the
    // folders are prepared: $HOME and the read-only paths bound read-only,
    // the writable paths, the closed root under $HOME (ClosedRoots), and the
    // pins of the packages folders, the git directories and the profile
    // workspace, and the gate stores kept in place (GateStores, #1508).
    // `ownNetwork` is the restore's network namespace (#1438 part b); the
    // load passes null and gets no network. `toolOverlay` (#1536) mounts the
    // tool directory (mounts.Tool) as an identity tmpfs overlay instead of a
    // plain read-only bind: a load step that builds the tree the tool's own
    // project sits in writes its copy targets' outputs into the project's
    // bin - the tool's own directory - and those writes must neither fail
    // the build on the read-only bind (MSB3021, #1536) nor reach the real
    // tool directory. The overlay keeps the real directory read-only (its
    // lower layer) and the writes die with the sandbox; false keeps the
    // plain read-only bind every other load runs under.
    internal static BuildSandbox Sandbox(string bubblewrapPath, ToolSandboxRoots roots, ToolSandboxMounts mounts, string sandboxSubject, RestoreNetwork? ownNetwork, bool toolOverlay = false)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(mounts);
        return new BuildSandbox(
            [mounts.Home.Home, .. mounts.ReadOnly],
            mounts.Writable,
            bubblewrapPath,
            mounts.Home,
            ClosedRoots: ClosedRoots(roots.Home),
            PinnedRoots: [.. PackagesPins(roots, sandboxSubject), .. mounts.Git.Pins, .. mounts.ProfileWorkspace.Pins],
            OwnNetwork: ownNetwork,
            GateStores: GateStores(roots, mounts.Tool),
            OverlayPaths: toolOverlay ? [mounts.Tool] : null);
    }

    // #1508 (the #1506 follow-up review): the real stores whose gate tool
    // folders the plan binds read-only (BuildSandbox.GateStores), so the
    // argument builder mounts each store and the folders above it on
    // themselves, as the lint's restore and build plans do since #1506: a
    // rename of an ancestor could move a store away and plant
    // `<store>/sy11a.lint/<ver>/tools/...` at its spelling for the next gate
    // run. The stores are the tool directory's own (a `--tool-path` store
    // such as /opt/tools/.store, GateToolDirectories.InstalledStore; none
    // from a bin/ dev build) and the host packages root, bound read-only as
    // a whole, its gate ids with it (a local gate tool resolves from it).
    // The run's packages folder is not one: it is the run's own writable
    // throwaway, deleted with the run, so no later gate run resolves a gate
    // tool from it. A store in the run's folders or under a closed tmpfs
    // (ClosedMounts, which carries the closed TMPDIR of ClosedRoots too)
    // needs none (GateToolDirectories.StoresToPin, the lint's answer).
    private static IReadOnlyList<string>? GateStores(ToolSandboxRoots roots, string tool)
    {
        string[] stores = GateToolDirectories.InstalledStore(tool) is { } toolStore ? [toolStore, roots.HostRoot] : [roots.HostRoot];
        return GateToolDirectories.StoresToPin(stores, [roots.Run, roots.RunFolder], roots.Home);
    }

    // #1413: the pin of the run's packages folder (SandboxRootPin),
    // compared by BuildProcess before the sandbox starts and after it
    // ended: the folder moved away - or a directory above it - and
    // replanted at its spelling, between the plan and the start or by the
    // sandbox's own code, is refused before the gate binds it or hands it
    // to the next sandbox of the tool. The spelling check runs again first,
    // so the pin holds the folder that spelling reaches now.
    // #1369 S3-1: the host packages root is pinned the same way, by the
    // real path the read-only bind uses: a root moved away and replanted
    // between the plan and the start, or by the sandbox's code, would hand
    // the next sandbox of the tool packages the gate never closed. The pin
    // reads it without following a link at its name (TakeUnlinked), as the
    // bind requires it reached without links. Both plans call Sandbox after
    // ToolHostPackagesRoot.ReadOnlyPaths, which creates a missing root (and
    // refuses a null one), so no root the bind accepts is absent here.
    internal static IReadOnlyList<SandboxRootPin> PackagesPins(ToolSandboxRoots roots, string sandboxSubject)
    {
        ArgumentNullException.ThrowIfNull(roots);
        RequireRunFolderAsSpelled(roots.RunFolder, sandboxSubject);
        return
        [
            SandboxRootPin.Take(roots.RunFolder, RunFolderWhat, "keep the run's packages folder in place while the tool runs"),
            SandboxRootPin.TakeUnlinked(roots.HostRoot, "the host's NuGet packages root", "keep the host's NuGet packages root in place while the tool runs"),
        ];
    }

    // The real directory of a read-only root: resolved through every link,
    // because a read-only bind of a linked spelling would leave the real
    // directory writable through --dev-bind / /. `fallback` is what the
    // refusal names when there is no spelled directory at all.
    internal static string RealReadOnlyRoot(string? spelled, string fallback, ReadOnlyRootWords words, string sandboxSubject)
    {
        string? real = string.IsNullOrEmpty(spelled) ? null : PathHelper.ResolveFinal(spelled);
        if (string.IsNullOrEmpty(real))
        {
            throw new BuildSandboxException(
                $"{words.Root} ({spelled ?? fallback}) cannot be resolved to a real path ({PathHelper.UnresolvableReason}); {sandboxSubject} cannot keep {words.Kept} read-only (decision 0009, #1369)");
        }

        if (string.Equals(Path.GetPathRoot(real), real, StringComparison.Ordinal))
        {
            throw new BuildSandboxException(
                $"{words.Root} {real} is a file system root; {sandboxSubject} cannot bind it read-only without closing the repository (decision 0009, #1369)");
        }

        return real;
    }

    private static string Normalised(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    // #1473: the folder the restore and load sandboxes start in - the
    // repository, by the spelling Resolve binds writable. The caller's own
    // cwd is no bind of the plans, and under a folder the sandbox closes
    // (~/.cache, /tmp) bwrap could not chdir into it; every path the steps
    // pass (the target, the request file, the tool assembly) is absolute,
    // so the start folder changes no meaning.
    public static string WorkingDirectory(string repositoryRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        return Normalised(repositoryRoot);
    }

    // The paths both plans resolve over the checked `roots` (#1369 S3-2):
    // the tool directory (ToolDirectory), the git state (ToolGitDirectories),
    // the writable roots - the repository, the run directory and, unless
    // `runFolderReadOnly` (the load), the run's packages folder - the
    // profile workspace (ProfileWorkspaceBind), and the read-only binds in
    // their order: the SDK, the run's packages folder when
    // `runFolderReadOnly`, the git state, the host packages root
    // (ToolHostPackagesRoot), the profile workspace, the tool directory and
    // the gate's tool folders (GateToolDirectories). #1510, #1511: with a
    // global or `--tool-path` layout's `<path>` as a whole before them
    // (GateToolDirectories.ToolPathFolder, the lint's answer too), so the
    // gate's launcher shims and the gate ids absent from its `.store` stay
    // read-only outside the read-only $HOME; the run's folders are its run
    // temp roots, as for GateStores. #1513: a local layout's store that is
    // not the host root (bound read-only whole below) is bound read-only as
    // a whole too (GateToolDirectories.LocalStoreFolder, the lint's answer),
    // so a gate id absent from it cannot be created there, when it is a
    // packages root the run knows (HostPackagesRoot.KnownRoots over the
    // host root and `roots.Home`); any other local store is refused. The
    // gate's folders are judged before the host root, the one bind this
    // creates when missing, so a refused plan creates nothing.
    internal static ToolPlanPaths ClosePaths(ToolSandboxRoots roots, string toolDirectory, string? workspace, bool runFolderReadOnly, string sandboxSubject)
    {
        ArgumentNullException.ThrowIfNull(roots);
        string tool = ToolDirectory(toolDirectory, roots, sandboxSubject);
        ToolClosedPaths git = ToolGitDirectories.Close(roots.Repository, sandboxSubject);
        string[] writable = runFolderReadOnly ? [roots.Repository, roots.Run] : [roots.Repository, roots.Run, roots.RunFolder];
        ToolClosedPaths profileWorkspace = ProfileWorkspaceBind.Close(workspace, roots.Home, writable, sandboxSubject);
        string?[] runTempRoots = [roots.Run, roots.RunFolder];
        IReadOnlyList<string> gateTools =
        [
            .. GateToolDirectories.ToolPathFolder(tool, Environment.ProcessPath, writable, runTempRoots, roots.Home, sandboxSubject),
            .. GateToolDirectories.LocalStoreFolder(tool, roots.HostRoot, HostPackagesRoot.KnownRoots(roots.HostRoot, roots.Home), writable, runTempRoots, roots.Home, sandboxSubject),
            .. GateToolDirectories.ReadOnlyFolders(tool, writable, sandboxSubject),
        ];
        string[] runFolder = runFolderReadOnly ? [roots.RunFolder] : [];
        string[] readOnly = [roots.Sdk, .. runFolder, .. git.ReadOnly, .. ToolHostPackagesRoot.ReadOnlyPaths(roots.HostRoot, roots.Home, writable, sandboxSubject, roots.Sandboxes), .. profileWorkspace.ReadOnly, tool, .. gateTools];
        return new ToolPlanPaths(tool, git, profileWorkspace, writable, readOnly);
    }

    private static ReadOnlyRootWords ToolDirectoryWords { get; } = new("the tool directory", "the tool");

    // The tool directory both plans bind read-only (#1369 S3-2, moved from
    // ToolLoadSandbox so the restore binds it too): its real path, which
    // must resolve through its links, must not be a file system root, must
    // be a directory, and must not be or contain $HOME, the repository or
    // the run directory (a read-only bind there would close them).
    private static string ToolDirectory(string toolDirectory, ToolSandboxRoots roots, string sandboxSubject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolDirectory);
        ArgumentNullException.ThrowIfNull(roots);
        string real = RealReadOnlyRoot(Normalised(toolDirectory), toolDirectory, ToolDirectoryWords, sandboxSubject);
        if (!Directory.Exists(real))
        {
            throw new BuildSandboxException(
                $"the tool directory {real} is not a directory; {sandboxSubject} cannot keep the tool read-only (decision 0009, #1369)");
        }

        RequireToolNotCovering(real, roots.Home, "$HOME", sandboxSubject);
        RequireToolNotCovering(real, roots.Repository, "the repository", sandboxSubject);
        RequireToolNotCovering(real, roots.Run, "the run directory", sandboxSubject);
        return real;
    }

    // A read-only tool directory that is or contains $HOME or a writable
    // root would close it (the read-only binds mount last), so the step
    // would fail later with an unnamed EROFS - or BuildSandboxArguments
    // would drop the bind under $HOME. The root is compared by its spelling
    // and by its real path.
    private static void RequireToolNotCovering(string tool, string root, string what, string sandboxSubject)
    {
        string real = PathHelper.ResolveFinal(root) is { Length: > 0 } resolved ? resolved : root;
        bool covered = PathHelper.EqualsOrUnder(root, tool, StringComparison.Ordinal)
            || PathHelper.EqualsOrUnder(real, tool, StringComparison.Ordinal);
        if (!covered)
        {
            return;
        }

        throw new BuildSandboxException(
            $"the tool directory {tool} is or contains {what} ({real}); {sandboxSubject} cannot bind it read-only without closing {what} (decision 0009, #1369)");
    }

    // How CreateRunDirectory's refusals name the folder it creates, and
    // what its absence stops.
    private sealed record RunFolderWords(string Folder, string Consequence);
}
