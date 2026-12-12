namespace Sy11a.Gate;

// #1369 S3-2: the gate's installed tool folders, bound read-only in every
// sandbox that runs repository code. An installed gate tool under the
// read-only $HOME is safe, but one outside $HOME (a `--tool-path` folder, a
// NuGet packages root NUGET_PACKAGES names elsewhere) is writable through
// `--dev-bind / /`, so a hostile restore or build could plant code the next
// gate run executes - and GateFilesCheck cannot catch that, because its
// manifest is embedded in the very assembly that would be planted.
//
// Two layouts are recognised, on the REAL path of the running tool's
// directory (AppContext.BaseDirectory):
//   - a local tool, run from the NuGet packages root:
//     `<root>/<id>/<ver>/tools/<tfm>/any`, the store being `<root>`;
//   - a global or `--tool-path` tool:
//     `<path>/.store/<id>/<ver>/<id>/<ver>/tools/<tfm>/any`, the store
//     being `<path>/.store` (checked first: its tail matches the local
//     layout too).
// The answer is every `<store>/<id>` of the gate's package ids that exists
// (the id folder, so every installed version is covered); a dev build run
// from bin/ matches neither layout and gets none.
// ReadOnlyFoldersIn answers the same for an explicit store (the lint's
// packages root, whatever layout the running tool has; the Opus review's
// MAJOR on #1369 S3-2). AbsentFoldersIn answers the ids that are NOT in
// such a store, which the restore plan creates empty and binds read-only
// (#1506), so a restore cannot create a gate tool folder there either.
//
// ToolPathFolder (#1510, #1511) answers the `<path>` of a global or
// `--tool-path` layout, bound read-only as a whole: the folders above
// cover the `.store/<id>` folders only, but `<path>` also holds the
// launcher shims (`<path>/sy11a-lint`, `<path>/sy11a-arch`, ... - the
// ToolCommandName of each gate tool, apphosts the next gate run starts),
// and a gate id absent from `.store` could be created there. One read-only
// bind of `<path>` keeps the shims, the whole store and every absent id
// read-only at once; the store's pin (BuildSandbox.GateStores) already
// mounts `<path>` and each folder above it on itself, so `<path>` cannot
// be renamed away either.
//
// LocalStoreFolder (#1513) answers the store of a local layout bound
// read-only as a whole when nothing else holds it: a local tool restored
// with another NUGET_PACKAGES than the run's packages root has only its
// present `<store>/<id>` folders bound, and an absent gate id there could
// be created through `--dev-bind / /`. A local layout's store must be a
// NuGet packages root the run knows (the plan's own root, NUGET_PACKAGES,
// `<real $HOME>/.nuget/packages`; HostPackagesRoot.KnownRoots): any other
// is refused, because a global layout launched as `dotnet <dll>` whose
// `.store` link drops `.store` from the real path reads as a local one.
//
// Refusals (BuildSandboxException, SY-SANDBOX), before anything is bound:
// a folder whose real path differs from its spelling (a link in it would
// carry the read-only bind elsewhere and leave the spelling writable), a
// folder that is or contains a writable root of the plan (the read-only
// bind, mounted after the writable ones, would close that root), and a
// local store that is no packages root the run knows.
internal static class GateToolDirectories
{
    // The PackageId of each gate tool (src/Sy11a.{Lint,Arch,Test,Docs,Git,Opsec}/*.csproj),
    // lower case, as NuGet spells the folders of both layouts.
    private static readonly string[] _packageIds = ["sy11a.lint", "sy11a.arch", "sy11a.test", "sy11a.docs", "sy11a.git", "sy11a.opsec"];

    // #1510: the ToolCommandName of each gate tool (the same csproj files),
    // the file names of the launcher shims in a global or `--tool-path`
    // layout's `<path>`.
    private static readonly string[] _commandNames = ["sy11a-lint", "sy11a-arch", "sy11a-test", "sy11a-docs", "sy11a-git", "sy11a-opsec"];

    // The checked folders the plan binds read-only: the gate's installed
    // tool folders beside `toolDirectory` (resolved through its links
    // first), each refused when reached through a link or when it is or
    // contains one of `writableRoots` (empty entries are skipped).
    internal static IReadOnlyList<string> ReadOnlyFolders(string toolDirectory, IReadOnlyList<string> writableRoots, string sandboxSubject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolDirectory);
        ArgumentNullException.ThrowIfNull(writableRoots);
        return Store(RealPath(toolDirectory)) is { } store ? ReadOnlyFoldersIn(store, writableRoots, sandboxSubject) : [];
    }

    // The same checked folders in an explicit store, whatever layout the
    // running tool has (#1369 S3-2, the Opus review's MAJOR): the lint's
    // restore binds an outside-$HOME packages root writable, so a gate tool
    // installed there as a LOCAL tool (`<root>/<id>`) must be bound
    // read-only even when this tool runs from a `.store` layout. A folder
    // strictly under a writable root stays allowed (its read-only bind
    // mounts after the writable one); one that is or contains a writable
    // root is refused, as is one reached through a link.
    internal static IReadOnlyList<string> ReadOnlyFoldersIn(string storeRoot, IReadOnlyList<string> writableRoots, string sandboxSubject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeRoot);
        ArgumentNullException.ThrowIfNull(writableRoots);
        IReadOnlyList<string> folders = InStore(RealPath(storeRoot));
        foreach (string folder in folders)
        {
            RequireNoLink(folder, ToolFolderWords, sandboxSubject);
            RequireNotCoveringWritable(folder, writableRoots, ToolFolderWords, sandboxSubject);
        }

        return folders;
    }

    // #1506: the `<store>/<id>` of each gate id that is NOT in the store
    // (no entry, no dangling link; the complement of ReadOnlyFoldersIn), in
    // the same real-path spelling. A restore whose writable roots reach the
    // store could create such a folder - `<id>/<ver>/tools/...`, a local
    // tool the next gate run may execute - and the restore retry reuses
    // the plan, so the plan makes each one an empty folder it binds
    // read-only (CreatePlaceholders). One that is or contains a writable
    // root is refused, as in ReadOnlyFoldersIn.
    internal static IReadOnlyList<string> AbsentFoldersIn(string storeRoot, IReadOnlyList<string> writableRoots, string sandboxSubject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeRoot);
        ArgumentNullException.ThrowIfNull(writableRoots);
        string store = RealPath(storeRoot);
        IReadOnlyList<string> present = InStore(store);
        string[] absent = [.. _packageIds.Select(id => Path.Combine(store, id)).Where(folder => !present.Contains(folder, StringComparer.Ordinal))];
        foreach (string folder in absent)
        {
            RequireNotCoveringWritable(folder, writableRoots, ToolFolderWords, sandboxSubject);
        }

        return absent;
    }

    // #1510, #1511: the `<path>` of the running tool's global or
    // `--tool-path` layout (`<path>/.store/<id>/<ver>/...`, resolved through
    // its links first) the plan binds read-only as a whole, or none: none
    // for a bin/ dev build and a local tool (LocalStoreFolder, #1513, holds
    // its absent ids, and refuses a local store that is no packages root
    // the run knows, which is how a global layout launched as `dotnet <dll>`
    // through a `.store` link reads here), none for a
    // `<path>` under a closed mount or in one of the run's temp roots
    // (UnderAClosedMount), and none for one under the real $HOME that no
    // writable root of the plan reaches - the read-only $HOME bind keeps
    // its shims and store read-only (~/.dotnet/tools, where the restore's
    // ~/.dotnet throwaway only hides the real folder). A `<path>` that is
    // a file system root, or is or contains $HOME or a writable root of
    // the plan, is refused: its read-only bind would close them.
    // #1510 (the Opus review's MAJOR): the tool directory is a real path,
    // so a link in the layout (`<path>/.store`, `.store/<id>` or
    // `.store/<id>/<ver>` elsewhere) drops `.store` from it, and `<path>`
    // with its shims would stay writable unseen. A repeated
    // `<id>/<ver>/<id>/<ver>` tail without `.store` above it is refused
    // (RequireStoreShape), and so is a launcher `processPath` (the running
    // process, Environment.ProcessPath) that is a gate shim beside a
    // `.store` its tool directory does not lie in as spelled
    // (RequireLauncherConsistent). A non-shim process (`dotnet` running a
    // local tool, a test host) or a shim folder without `.store` adds none.
    // m1: a `<path>` that is or contains a writable root is refused even
    // where the read-only $HOME holds it; one $HOME does not hold is first
    // refused when it is a file system root or is or contains $HOME (the
    // more specific refusals).
    internal static IReadOnlyList<string> ToolPathFolder(string toolDirectory, string? processPath, IReadOnlyList<string> writableRoots, IReadOnlyList<string?> runTempRoots, string? home, string sandboxSubject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolDirectory);
        ArgumentNullException.ThrowIfNull(writableRoots);
        ArgumentNullException.ThrowIfNull(runTempRoots);
        string realTool = RealPath(toolDirectory);
        RequireStoreShape(realTool, sandboxSubject);
        RequireLauncherConsistent(processPath, realTool, sandboxSubject);
        return ToolPathOf(realTool) is { } toolPath ? WholeFolder(toolPath, writableRoots, new WholeFolderScope(runTempRoots, home, ToolPathWords), sandboxSubject) : [];
    }

    // #1513: the store of the running tool's LOCAL layout
    // (`<store>/<id>/<ver>/tools/<tfm>/any`, resolved through its links
    // first) the plan binds read-only as a whole, or none. A local tool
    // restored with another NUGET_PACKAGES than the run's packages root, in
    // a store outside $HOME, had only its present `<store>/<id>` folders
    // bound, so an absent gate id there was creatable through
    // `--dev-bind / /`; and a global layout launched as `dotnet <dll>`
    // (no launcher check) whose `.store` or `.store/<id>` link drops `.store`
    // from the real path reads as this layout too (the follow-up review's
    // m-a, m-b on #1510). None for a bin/ dev build and a global or
    // `--tool-path` layout (ToolPathFolder's), none when the store is
    // `ownStore`, the plan's own packages root (the lint's
    // Trust.PackagesRoot, the arch's host root), which the plan binds
    // read-only, holds with #1506 placeholders, or leaves to the read-only
    // $HOME itself; and, as for ToolPathFolder, none under a closed mount
    // or in a run temp root, or under the real $HOME that no writable root
    // reaches. One bind of the store keeps every id read-only at once, with
    // nothing created on disk, in every plan family alike, and the store's
    // pin (BuildSandbox.GateStores, InstalledStore) already holds it against
    // renames. The refusals are ToolPathFolder's, in the local store's
    // words: a file system root, a store that is or contains $HOME (when
    // $HOME does not hold it), one that is or contains a writable root of
    // the plan, or one reached through a link.
    // The follow-up review's m-a, m-b on #1510: the store must be a NuGet
    // packages root the run knows, compared by real path: `ownStore` or one
    // of `knownRoots` (the caller's HostPackagesRoot.KnownRoots: the
    // process's NUGET_PACKAGES and `<real $HOME>/.nuget/packages`; empty or
    // relative entries are skipped). A known root that is not `ownStore`
    // gets the whole-store bind above; any other local store is refused,
    // under a closed mount or the read-only $HOME too: it is where a link
    // at `.store`, `.store/<id>` or `.store/<id>/<ver>` of a global layout
    // launched as `dotnet <dll>` leads, and that layout's real `<path>`
    // with its launcher shims cannot be told from it.
    internal static IReadOnlyList<string> LocalStoreFolder(string toolDirectory, string? ownStore, IReadOnlyList<string?> knownRoots, IReadOnlyList<string> writableRoots, IReadOnlyList<string?> runTempRoots, string? home, string sandboxSubject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolDirectory);
        ArgumentNullException.ThrowIfNull(knownRoots);
        ArgumentNullException.ThrowIfNull(writableRoots);
        ArgumentNullException.ThrowIfNull(runTempRoots);
        string realTool = RealPath(toolDirectory);
        RequireStoreShape(realTool, sandboxSubject);
        if (ToolPathOf(realTool) is not null || Store(realTool) is not { } store)
        {
            return [];
        }

        if (string.Equals(RealRootOrNull(ownStore), store, StringComparison.Ordinal))
        {
            return [];
        }

        RequireKnownStore(store, [ownStore, .. knownRoots], sandboxSubject);
        return WholeFolder(store, writableRoots, new WholeFolderScope(runTempRoots, home, LocalStoreWords), sandboxSubject);
    }

    // #1513 (m-a): a local store whose real path is none of the known
    // roots' real paths is refused, naming the store and those roots.
    private static void RequireKnownStore(string store, IReadOnlyList<string?> knownRoots, string sandboxSubject)
    {
        string[] known = [.. knownRoots.Select(root => RealRootOrNull(root)).OfType<string>().Distinct(StringComparer.Ordinal)];
        if (known.Contains(store, StringComparer.Ordinal))
        {
            return;
        }

        string named = known.Length is 0 ? "none" : string.Join(", ", known);
        throw new BuildSandboxException(
            $"the gate's local tool store {store} is not a NuGet packages root the run knows (the known roots: {named}); a global or --tool-path layout launched as dotnet <dll> through a link at .store reads as a local one, so {sandboxSubject} cannot tell where the gate's launchers and store lie to keep them read-only; restore the tool into one of the known roots, or run the gate with NUGET_PACKAGES set to that store (decision 0009, #1513)");
    }

    // #1513: the real path of a known packages root, or null for an empty
    // or relative one.
    private static string? RealRootOrNull(string? root) =>
        root is { Length: > 0 } && Path.IsPathFullyQualified(root) ? RealPath(root) : null;

    // The words of the per-folder refusals (#1369 S3), which the #1510
    // tool-path folder keeps for its writable-root and link refusals;
    // #1510's words for a tool-path folder's placement refusals; #1513's
    // for every refusal of a local store.
    private static FolderWords ToolFolderWords { get; } = new("the gate's tool folder", "the gate's tools", "#1369 S3");

    private static WholeFolderWords ToolPathWords { get; } = new(new FolderWords("the gate's tool-path folder", "the gate's launchers and store", "#1510"), ToolFolderWords);

    private static FolderWords LocalStoreFolderWords { get; } = new("the gate's local tool store", "the gate's tool folders in it", "#1513");

    private static WholeFolderWords LocalStoreWords { get; } = new(LocalStoreFolderWords, LocalStoreFolderWords);

    // #1510, #1511 (shared with #1513): `folder` as the plan's read-only
    // bind, or none when a closed mount, a run temp root or the read-only
    // $HOME holds it (ToolPathFolder's comment); refused when it is a file
    // system root or is or contains $HOME (where $HOME does not hold it),
    // and when it is or contains a writable root of the plan (always, m1).
    private static IReadOnlyList<string> WholeFolder(string folder, IReadOnlyList<string> writableRoots, WholeFolderScope scope, string sandboxSubject)
    {
        if (UnderAClosedMount(folder, scope.RunTempRoots, scope.Home))
        {
            return [];
        }

        bool held = HeldByTheReadOnlyHome(folder, writableRoots, scope.Home);
        if (!held)
        {
            RequireWholeFolderBindable(folder, scope.Home, scope.Words.Placement, sandboxSubject);
        }

        RequireNotCoveringWritable(folder, writableRoots, scope.Words.Bind, sandboxSubject);
        if (held)
        {
            return [];
        }

        RequireNoLink(folder, scope.Words.Bind, sandboxSubject);
        return [folder];
    }

    // #1510 (the Opus review's MAJOR, shape check): a real tool directory
    // with the global layout's repeated `<id>/<ver>/<id>/<ver>/tools/<tfm>/any`
    // tail but no `.store` above it was reached through a link in the
    // layout, so its `<path>` cannot be told: refused.
    private static void RequireStoreShape(string realTool, string sandboxSubject)
    {
        string[] parts = Parts(realTool);
        if (!LinkedStoreShape(parts))
        {
            return;
        }

        throw new BuildSandboxException(
            $"the gate's tool directory {realTool} has the global tool layout's <id>/<ver>/<id>/<ver> tail without .store above it, so a link in the layout carried it elsewhere; {sandboxSubject} cannot find the tool-path folder to keep the gate's launchers and store read-only (decision 0009, #1510)");
    }

    // #1510 (the Opus review's MAJOR, launcher check): when `processPath` is
    // a gate shim (its file name a ToolCommandName) in a folder holding a
    // `.store` entry, that folder is the tool path: the entry must resolve
    // as spelled (no link at it or above it), and the real tool directory
    // must lie under it with no link between `.store` and itself, in the
    // global layout of that folder (so the answer is ToolPathOf's). A link
    // there would leave its target writable with `<folder>` bound read-only.
    // A shim replaced while the gate runs reads `<path>/sy11a-lint (deleted)`
    // (/proc/self/exe): the suffix is stripped first, so the check still runs.
    private static void RequireLauncherConsistent(string? processPath, string realTool, string sandboxSubject)
    {
        string? launcher = WithoutDeletedSuffix(processPath);
        if (launcher is not { Length: > 0 }
            || !_commandNames.Contains(Path.GetFileName(launcher), StringComparer.Ordinal)
            || Path.GetDirectoryName(Path.GetFullPath(launcher)) is not { Length: > 0 } folder)
        {
            return;
        }

        string storeEntry = Path.Combine(folder, ".store");
        if (!Path.Exists(storeEntry) && new FileInfo(storeEntry).LinkTarget is null)
        {
            return;
        }

        if (ReachedOtherThanSpelled(storeEntry) is { } reached)
        {
            throw new BuildSandboxException(
                $"the gate's store {storeEntry} beside the launcher {processPath} is reached through a link ({reached}); {sandboxSubject} binds the tool-path folder {folder} read-only by its spelling, which leaves the link's target writable, so it cannot keep the gate's tools read-only (decision 0009, #1510)");
        }

        if (string.Equals(ToolPathOf(realTool), Path.TrimEndingDirectorySeparator(folder), StringComparison.Ordinal)
            && LinkBetween(storeEntry, realTool) is null)
        {
            return;
        }

        throw new BuildSandboxException(
            $"the gate's tool directory {realTool} does not lie in the store {storeEntry} beside the launcher {processPath} as spelled (a link in the layout carried it elsewhere); {sandboxSubject} binds the tool-path folder {folder} read-only by its spelling, which leaves the link's target writable, so it cannot keep the gate's tools read-only (decision 0009, #1510)");
    }

    // #1510 (the follow-up review's minor): `processPath` without the
    // " (deleted)" suffix Linux gives the link of a replaced executable.
    private static string? WithoutDeletedSuffix(string? processPath)
    {
        const string Deleted = " (deleted)";
        return processPath?.EndsWith(Deleted, StringComparison.Ordinal) is true ? processPath[..^Deleted.Length] : processPath;
    }

    // #1510: the first folder from below `store` down to `realTool` that
    // does not resolve as spelled, or null when every one does.
    private static string? LinkBetween(string store, string realTool)
    {
        string[] storeParts = Parts(store);
        string[] parts = Parts(realTool);
        for (int count = storeParts.Length + 1; count <= parts.Length; count++)
        {
            string folder = string.Join(Path.DirectorySeparatorChar, parts, 0, count);
            if (ReachedOtherThanSpelled(folder) is not null)
            {
                return folder;
            }
        }

        return null;
    }

    // #1510: a `<path>` under the real $HOME (by its spelling or real path)
    // and outside every writable root of the plan: the read-only $HOME
    // bind keeps it read-only. With no home (the probe, the decision-time
    // plan) nothing is held, and the plan binds `<path>` - fail closed.
    private static bool HeldByTheReadOnlyHome(string toolPath, IReadOnlyList<string> writableRoots, string? home)
    {
        return home is { Length: > 0 }
            && BuildSandboxArguments.SpelledAndReal(home).Any(spelling => PathHelper.EqualsOrUnder(toolPath, spelling, StringComparison.Ordinal))
            && !writableRoots
                .Where(root => !string.IsNullOrWhiteSpace(root))
                .SelectMany(root => BuildSandboxArguments.SpelledAndReal(root))
                .Any(spelling => PathHelper.EqualsOrUnder(toolPath, spelling, StringComparison.Ordinal));
    }

    // #1510 (#1513: for a local store too, in its words): a folder that is
    // a file system root, or is or contains $HOME (by its spelling or real
    // path): a read-only bind there would close the repository and the
    // run's folders, or cover the read-only $HOME bind and the mounts
    // nested in it.
    private static void RequireWholeFolderBindable(string folder, string? home, FolderWords words, string sandboxSubject)
    {
        if (string.Equals(Path.GetPathRoot(folder), folder, StringComparison.Ordinal))
        {
            throw new BuildSandboxException(
                $"{words.Folder} {folder} is a file system root; {sandboxSubject} cannot bind it read-only to keep {words.Kept} read-only without closing the repository (decision 0009, {words.Issue})");
        }

        if (home is not { Length: > 0 } || !BuildSandboxArguments.SpelledAndReal(home).Any(spelling => PathHelper.EqualsOrUnder(spelling, folder, StringComparison.Ordinal)))
        {
            return;
        }

        throw new BuildSandboxException(
            $"{words.Folder} {folder} is or contains $HOME ({home}); {sandboxSubject} cannot bind it read-only to keep {words.Kept} read-only without covering $HOME (decision 0009, {words.Issue})");
    }

    // #1506: creates each placeholder of AbsentFoldersIn as an empty folder
    // (the plan calls this after every refusal of its lists, before any
    // sandbox of it runs), then refuses one reached through a link, as
    // ReadOnlyFoldersIn does. A folder that cannot be created is the plan's
    // BuildSandboxException (SY-SANDBOX), never a skipped bind: the argument
    // builder would refuse the missing read-only path anyway.
    internal static void CreatePlaceholders(IReadOnlyList<string> folders, string sandboxSubject)
    {
        ArgumentNullException.ThrowIfNull(folders);
        foreach (string folder in folders)
        {
            RequireStoreResolvesAsSpelled(folder, sandboxSubject);
            try
            {
                _ = Directory.CreateDirectory(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new BuildSandboxException(
                    $"the gate's tool folder placeholder {folder} cannot be created: {ex.Message}; {sandboxSubject} binds it read-only so the restore cannot plant a gate tool there (decision 0009, #1506)", ex);
            }

            RequireNoLink(folder, ToolFolderWords, sandboxSubject);
        }
    }

    // #1506 (the Opus final review's minor 3): the store a placeholder is
    // made in resolves to its own spelling BEFORE anything is created, so
    // Directory.CreateDirectory never makes a folder through a link in
    // the store's chain (at the link's target); RequireNoLink after the
    // creation then judges the folder itself.
    private static void RequireStoreResolvesAsSpelled(string folder, string sandboxSubject)
    {
        string store = Path.GetDirectoryName(folder) ?? folder;
        if (ReachedOtherThanSpelled(store) is not { } reached)
        {
            return;
        }

        throw new BuildSandboxException(
            $"the store {store} of the gate's tool folder placeholder {folder} is reached through a link ({reached}); {sandboxSubject} would create the placeholder at the link's target and bind its spelling, so it cannot keep the gate's tools read-only (decision 0009, #1506)");
    }

    // #1506: every `<store>/<id>` of the gate's ids, there or not, in the
    // store's real-path spelling (AbsentFoldersIn's and ReadOnlyFoldersIn's).
    internal static IReadOnlyList<string> AllFoldersIn(string storeRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeRoot);
        string store = RealPath(storeRoot);
        return [.. _packageIds.Select(id => Path.Combine(store, id))];
    }

    // #1506: the real path of a store, the spelling its folders carry and
    // the sandbox keeps in place (BuildSandbox.GateStores).
    internal static string RealStore(string storeRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeRoot);
        return RealPath(storeRoot);
    }

    // #1506: the real store of the running tool's layout, or null (a bin/
    // dev build): the store ReadOnlyFolders binds the gate's folders of.
    internal static string? InstalledStore(string toolDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolDirectory);
        return Store(RealPath(toolDirectory));
    }

    // #1506, #1508: the stores a plan keeps in place (BuildSandbox.GateStores),
    // from the real stores whose gate tool folders it binds read-only:
    // each once, without one under a closed mount (UnderAClosedMount); null
    // when none is left. The lint's restore and build plans and the arch
    // tool plans (ToolSandboxPlan.Sandbox) pin through this one answer.
    internal static IReadOnlyList<string>? StoresToPin(IEnumerable<string> stores, IReadOnlyList<string?> runTempRoots, string? home)
    {
        ArgumentNullException.ThrowIfNull(stores);
        string[] kept = [.. stores.Distinct(StringComparer.Ordinal).Where(store => !UnderAClosedMount(store, runTempRoots, home))];
        return kept.Length is 0 ? null : kept;
    }

    // #1506 (moved from the lint's plan for #1508): whether a real path
    // lies under a mount every sandbox closes with a tmpfs (/tmp, /run and,
    // with a home, the closed home folders; SandboxHomeTmpfs.ClosedMounts),
    // by each root's spelling or real path, where nothing the sandboxed
    // code does reaches the host's tree; or in one of the run's own temp
    // roots (`runTempRoots`, empty entries skipped). Those are exempt for
    // another reason: in the lint's plans a TMPDIR such as /var/tmp is not
    // under a tmpfs of its own (the arch tool plans refuse a TMPDIR outside
    // /tmp and the real $HOME, RunTempDirectory.Resolve), but a store there
    // is the run's per-run throwaway, created fresh and deleted with the
    // run, so no later gate run resolves a gate tool from it.
    internal static bool UnderAClosedMount(string realPath, IReadOnlyList<string?> runTempRoots, string? home)
    {
        ArgumentNullException.ThrowIfNull(realPath);
        ArgumentNullException.ThrowIfNull(runTempRoots);
        string?[] hidden = [.. runTempRoots, .. BuildSandboxArguments.ClosedMounts(home)];
        return hidden.Any(root => root is { Length: > 0 }
            && (SandboxHomeGuards.EqualsOrUnder(realPath, root)
                || (PathHelper.ResolveFinal(root) is { Length: > 0 } realRoot && SandboxHomeGuards.EqualsOrUnder(realPath, realRoot))));
    }

    // #1506 (the Opus final review's minor 2): before the restore's retry
    // reuses the plan, each gate tool folder the plan binds read-only is
    // still a directory at its own spelling - none removed (the argument
    // builder would refuse the missing read-only path, but this names it)
    // and none swapped for a link (RequireNoLink).
    internal static void RequireInPlace(IReadOnlyList<string> folders, string sandboxSubject)
    {
        ArgumentNullException.ThrowIfNull(folders);
        foreach (string folder in folders)
        {
            if (!Directory.Exists(folder) && new FileInfo(folder).LinkTarget is null)
            {
                throw new BuildSandboxException(
                    $"the gate's tool folder {folder} the plan binds read-only is gone before the restore's retry; {sandboxSubject} cannot keep the gate's tools read-only (decision 0009, #1506)");
            }

            RequireNoLink(folder, ToolFolderWords, sandboxSubject);
        }
    }

    // Every `<store>/<id>` of the gate's ids that is there (a dangling
    // link included, so the link refusal names it), when `toolDirectory`
    // lies in a recognised layout; none otherwise.
    internal static IReadOnlyList<string> Installed(string toolDirectory) =>
        Store(toolDirectory) is { } store ? InStore(store) : [];

    // The store of the two layouts (the class comment), or null; null too
    // for the repeated tail without `.store` (#1510, LinkedStoreShape),
    // whose `<root>` would be a wrong store.
    internal static string? Store(string toolDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolDirectory);
        string[] parts = Parts(toolDirectory);
        if (!LocalLayout(parts) || LinkedStoreShape(parts))
        {
            return null;
        }

        int n = parts.Length;
        int storeParts = GlobalLayout(parts) ? n - 7 : n - 5;
        return string.Join(Path.DirectorySeparatorChar, parts, 0, storeParts);
    }

    // #1510: the `<path>` above `.store` when `toolDirectory` lies in the
    // global or `--tool-path` layout; null for a local tool or a bin/ build.
    private static string? ToolPathOf(string toolDirectory)
    {
        string[] parts = Parts(toolDirectory);
        if (!LocalLayout(parts) || !GlobalLayout(parts))
        {
            return null;
        }

        string toolPath = string.Join(Path.DirectorySeparatorChar, parts, 0, parts.Length - 8);
        return toolPath.Length is 0 ? Path.GetPathRoot(Path.GetFullPath(toolDirectory)) : toolPath;
    }

    // The components of a tool directory's full spelling.
    private static string[] Parts(string toolDirectory) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(toolDirectory)).Split(Path.DirectorySeparatorChar);

    // `<store>/<id>/<ver>/tools/<tfm>/any`, the tail both layouts share.
    private static bool LocalLayout(string[] parts)
    {
        int n = parts.Length;
        return n >= 7
            && string.Equals(parts[n - 1], "any", StringComparison.Ordinal)
            && string.Equals(parts[n - 3], "tools", StringComparison.Ordinal)
            && _packageIds.Contains(parts[n - 5], StringComparer.Ordinal);
    }

    // `<path>/.store/<id>/<ver>/<id>/<ver>/tools/<tfm>/any`.
    private static bool GlobalLayout(string[] parts) =>
        RepeatedTail(parts) && parts.Length >= 9 && string.Equals(parts[^8], ".store", StringComparison.Ordinal);

    // `<id>/<ver>/<id>/<ver>/tools/<tfm>/any`, the global layout's tail.
    private static bool RepeatedTail(string[] parts)
    {
        int n = parts.Length;
        return n >= 8
            && LocalLayout(parts)
            && string.Equals(parts[n - 7], parts[n - 5], StringComparison.Ordinal)
            && string.Equals(parts[n - 6], parts[n - 4], StringComparison.Ordinal);
    }

    // #1510: the repeated tail without `.store` above it (a link in the
    // layout dropped it from the real path).
    private static bool LinkedStoreShape(string[] parts) => RepeatedTail(parts) && !GlobalLayout(parts);

    // Every `<store>/<id>` of the gate's ids that exists or is a link.
    private static IReadOnlyList<string> InStore(string store)
    {
        return
        [
            .. _packageIds
                .Select(id => Path.Combine(store, id))
                .Where(folder => Path.Exists(folder) || new FileInfo(folder).LinkTarget is not null),
        ];
    }

    // The real path of `path` (its full spelling when it does not resolve;
    // RequireNoLink then refuses what lies through the unresolvable part).
    private static string RealPath(string path)
    {
        string spelled = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return PathHelper.ResolveFinal(spelled) is { Length: > 0 } resolved ? resolved : spelled;
    }

    // What `path` resolves to when that is not its own spelling (its real
    // path, or "unresolvable: <reason>"), for the link refusals; null when
    // it resolves as spelled.
    private static string? ReachedOtherThanSpelled(string path)
    {
        string? real = PathHelper.ResolveFinal(path);
        if (real is { Length: > 0 } && string.Equals(Path.TrimEndingDirectorySeparator(real), path, StringComparison.Ordinal))
        {
            return null;
        }

        return real is { Length: > 0 } ? real : $"unresolvable: {PathHelper.UnresolvableReason}";
    }

    // A folder reached through a link: its real path is not its spelling.
    // Named in `words` (ToolFolderWords, or a local store's, #1513).
    private static void RequireNoLink(string folder, FolderWords words, string sandboxSubject)
    {
        if (ReachedOtherThanSpelled(folder) is not { } reached)
        {
            return;
        }

        throw new BuildSandboxException(
            $"{words.Folder} {folder} is reached through a link ({reached}); {sandboxSubject} binds it read-only by its spelling, which the link could carry elsewhere, so it cannot keep {words.Kept} read-only (decision 0009, {words.Issue})");
    }

    // A folder that is or contains a writable root, by the root's spelling
    // or its real path (BuildSandboxArguments.SpelledAndReal). Named in
    // `words` (ToolFolderWords, or a local store's, #1513).
    private static void RequireNotCoveringWritable(string folder, IReadOnlyList<string> writableRoots, FolderWords words, string sandboxSubject)
    {
        foreach (string root in writableRoots.Where(root => !string.IsNullOrWhiteSpace(root)))
        {
            if (BuildSandboxArguments.SpelledAndReal(root).Any(spelling => PathHelper.EqualsOrUnder(spelling, folder, StringComparison.Ordinal)))
            {
                throw new BuildSandboxException(
                    $"{words.Folder} {folder} is or contains the writable root {root}; {sandboxSubject} cannot keep {words.Kept} read-only without closing that root (decision 0009, {words.Issue})");
            }
        }
    }

    // How a refusal names the folder, what its bind keeps read-only, and
    // the issue it cites.
    private sealed record FolderWords(string Folder, string Kept, string Issue);

    // #1513: WholeFolder's words: `Placement` for its file system root and
    // $HOME refusals, `Bind` for its writable-root and link refusals.
    private sealed record WholeFolderWords(FolderWords Placement, FolderWords Bind);

    // #1513: where WholeFolder looks for what already holds the folder.
    private sealed record WholeFolderScope(IReadOnlyList<string?> RunTempRoots, string? Home, WholeFolderWords Words);
}
