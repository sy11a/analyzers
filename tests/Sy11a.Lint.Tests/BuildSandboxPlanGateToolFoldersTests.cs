using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1369 S3-2: the lint's build and restore plans (<see cref="BuildSandboxPlan"/>) bind the gate's installed tool folders beside
/// the running lint read-only (<c>&lt;store&gt;/sy11a.{lint,arch,test,docs}</c> that exist, GateToolDirectories), after the
/// tool directory, so a build or restore cannot plant code the next gate run executes where the store lies outside the
/// read-only <c>$HOME</c>; a sibling that holds a writable root of the plan is refused. The plans read the tool directory from
/// <see cref="AppContext.BaseDirectory"/>, so the rows point it (the <c>APP_CONTEXT_BASE_DIRECTORY</c> data it reads) at a
/// fixture store and put it back: process wide, so the class runs alone.
/// The Opus review's MAJOR on #1369 S3-2: the restore binds a packages root outside <c>$HOME</c> writable, so the gate's ids
/// installed there as local tools (<c>&lt;Trust.PackagesRoot&gt;/&lt;id&gt;</c>) are bound read-only in both plans whatever
/// layout the running lint has (a <c>bin/</c> dev build, a <c>.store</c> tool elsewhere). Vacuity: the rows of
/// <see cref="APackagesRootOutsideTheToolsLayout_HasItsGateIdsBoundReadOnly"/> fail on HEAD~1, which bound only the folders
/// beside the running tool; <see cref="AToolInThePackagesRoot_BindsEachGateIdOnce"/> guards the dedupe of the new second
/// source and passes there too. Those rows run with no prepared <c>$HOME</c> (the restore then treats the packages root as
/// outside it and binds it writable).
/// The review minor on that fix: the packages root's ids are bound only where the restore binds that root writable
/// (BindsOutsidePackagesRootWritable): under a prepared <c>$HOME</c> the read-only <c>$HOME</c> bind already covers them, and
/// binding them there broke a cold <c>.nuget</c> throwaway seed and a <c>NUGET_PACKAGES</c> under <c>$HOME</c>. Vacuity: the
/// under-<c>$HOME</c> row of <see cref="APreparedHome_BindsThePackagesRootsGateIdsOnlyOutsideIt"/> fails on 05de53b50,
/// which bound <c>&lt;packages&gt;/sy11a.arch</c> whatever the home; the outside row passes there too.
/// The security review on that minor: a packages root under <c>$HOME</c> at or under a configured writable home root
/// (<c>RestoreHome.WritableHomeRoots</c>, a <c>NUGET_PACKAGES</c> there) is bound writable by the restore too, so its ids are
/// bound read-only in the restore as well (RestoreWritesPackagesRoot). Vacuity: the restore list of
/// <see cref="APackagesRootUnderAWritableHomeRoot_HasItsGateIdsBoundReadOnlyInTheRestore"/> fails on 75debd00b, which added
/// them only outside <c>$HOME</c>; its build list passes there too (the build drops the writable home roots and binds the
/// packages root itself read-only, which covers its ids).
/// The delta review's MAJOR on that fix: a packages root under <c>$HOME</c> and strictly inside the repository (no configured
/// writable home root) stays writable through the repository bind, so its ids are bound read-only whenever a writable root of
/// the restore reaches the root, by spelling or real path (AWritableRootReachesPackagesRoot). Vacuity: the restore list of
/// <see cref="APackagesRootInsideTheRepositoryUnderHome_HasItsGateIdsBoundReadOnly"/> and the row of
/// <see cref="APackagesRootLinkedIntoTheRepository_HasItsGateIdsBoundReadOnlyInTheRestore"/> fail on HEAD~1, which added them
/// only outside <c>$HOME</c> or under a configured writable home root.
/// #1506: where a writable root of the restore reaches the packages root, the restore plan also binds each gate id ABSENT
/// there read-only, as an empty placeholder folder <c>&lt;real packages root&gt;/&lt;id&gt;</c> it creates (after every
/// refusal), after all its other read-only paths and in the gate's id order, so the restore cannot plant a gate tool there;
/// the build plan, made after the restore, then finds them and binds every id. The packages root of the rows is a temp folder
/// (the plan writes there now). The exact lists above gained those entries; under a prepared <c>$HOME</c> no writable root
/// reaches, no placeholder. Vacuity: the updated restore and build lists, the rows of
/// <see cref="ThePlaceholders_AreEmptyFoldersTheRestorePlanCreates"/>, <see cref="AnAbsentGateIdHoldingTheWorkingDirectory_IsRefused"/>,
/// <see cref="APackagesRootTheGateCannotWrite_IsRefusedForTheFirstPlaceholder"/> and
/// <see cref="ARegularFileAtAGateId_IsBoundAsItIsAndGetsNoPlaceholder"/> fail on HEAD~1, which made none;
/// <see cref="ADanglingLinkAtAGateId_IsRefusedAsALink_BeforeAnyPlaceholder"/> and the under-<c>$HOME</c> row guard what
/// HEAD~1 already did and pass there.
/// #1506's follow-up: a packages root the restore home's preparation refuses anyway (RestoreHomeBinds holds it to its own
/// spelling, and it does not resolve to it) gets no placeholder, so it keeps that refusal: the restore list of
/// <see cref="APackagesRootLinkedIntoTheRepository_HasItsGateIdsBoundReadOnlyInTheRestore"/> lost its placeholders and fails
/// on HEAD~2, which made them. And a packages root whose REAL path lies outside the real <c>$HOME</c> counts as reached
/// whatever its spelling (RealPackagesRootOpenOutsideTheHome): the row of
/// <see cref="AWarmNuGetWhosePackagesLinkOutsideTheHome_HasItsGateIdsBoundAtTheRealPath"/> fails on HEAD~2, which bound
/// nothing there; <see cref="AWarmNuGetWhosePackagesLinkUnderTmp_IsNotReached"/> guards the /tmp exclusion and passes there.
/// #1506 (the Opus final review's MAJOR): both plans name the real stores whose gate id folders they bind read-only
/// (<see cref="BuildSandbox.GateStores"/>: the running tool's store, and the packages root when its ids are bound), deduped,
/// none under /tmp, /run or a closed home folder, null when none is left; and the restore's rechecks take the plan and refuse
/// a gate id folder of its own read-only list that was removed or swapped for a link (minor 2). The <c>GateStores_</c> rows that
/// expect a store skip where the temp root lies under /tmp or /run (local-ci's TMPDIR does not). Vacuity: every
/// <c>GateStores_</c> and <c>Recheck_</c> row fails on the commit before "#1506 review MAJOR", where BuildSandbox has no
/// GateStores member and the rechecks take no plan (compile level); behaviourally the refusal rows fail there (no check), and
/// <see cref="Recheck_WithThePlanAndNothingChanged_Passes"/> is a guard that would pass.
/// #1510, #1511: the <c>global</c> row of <see cref="APackagesRootOutsideTheToolsLayout_HasItsGateIdsBoundReadOnly"/> runs the
/// lint from a <c>--tool-path</c> layout outside any home, so both plans now bind its <c>&lt;path&gt;</c> read-only right after
/// the tool directory (where the temp root is not under /tmp or /run, which exempts it); that row fails on HEAD~1. The rows of
/// the tool-path folder itself are <see cref="BuildSandboxPlanToolPathFolderTests"/>. The plumbing the two classes share
/// (the request, the plans, the id folders) is <see cref="GateToolFolderPlans"/>.
/// #1513: the fixture store (<c>&lt;root&gt;/store</c>) is not the packages root, so both plans now bind it read-only whole right
/// after the tool directory (GateToolDirectories.LocalStoreFolder) where the temp root is not under /tmp or /run: the exact
/// lists that name <c>Beside</c> gained it, their #1506 binds and placeholders of the packages root unchanged, and the sibling
/// refusal of <see cref="ASiblingHoldingTheRunDirectory_IsRefusedInTheBuildSandboxsWords"/> names the store, which holds the
/// run directory too. <see cref="AToolInThePackagesRoot_BindsEachGateIdOnce"/> (the store is the packages root) gets none. Those
/// updated rows fail on the fix's parent (c7ee5b99b), which bound no store, where the temp root is open; the rows of the store
/// itself are <see cref="BuildSandboxPlanLocalStoreFolderTests"/>.
/// #1513 (the m-a follow-up, 531e050d4): a local store must be a packages root the run knows (the packages root,
/// NUGET_PACKAGES, <c>&lt;home&gt;/.nuget/packages</c>), else both plans refuse it. The class's default tool is now a
/// <c>bin/</c> dev build (no store), so the #1506 rows keep their packages root lists with the tool directory alone
/// (<c>DevBuild</c>); the rows of the folders beside a tool in a store (both plans, --self-policy, the sibling refusal, the
/// gate stores) run from the fixture store with a prepared <c>$HOME</c> whose <c>.nuget/packages</c> links to it
/// (KnowTheStore; no process-wide NUGET_PACKAGES), so their lists start with the home and the sibling refusal speaks in the
/// local store's words. The rows of the packages root under the home moved it to <c>&lt;home&gt;/packages</c> to leave
/// <c>.nuget/packages</c> to that link, and <c>GateStores_NoPreparedHome_...</c> is now
/// <see cref="GateStores_APackagesRootOutsideTheHome_AreTheToolsStoreAndThePackagesRoot"/>.
/// </summary>
[Collection(SerialName)]
[UnsupportedOSPlatform("windows")]
public sealed class BuildSandboxPlanGateToolFoldersTests : IDisposable
{
    public const string SerialName = "Gate tool folders (AppContext.BaseDirectory)";

    [CollectionDefinition(SerialName, DisableParallelization = true)]
    public sealed class GateToolFoldersSerial;

    private const string BaseDirectoryKey = GateToolFolderPlans.BaseDirectoryKey;

    private const string NetCore = GateToolFolderPlans.NetCore;

    private const string AnyBubblewrap = GateToolFolderPlans.AnyBubblewrap;

    private readonly object? _baseDirectory = AppContext.GetData(BaseDirectoryKey);

    private readonly string _root = PathHelper.ResolveFinal(Directory.CreateTempSubdirectory("sy11a-gate-tool-folders-").FullName)!;

    // The lint's default tool directory: a bin/ dev build, which has no store (#1513: the #1506 rows keep their packages root
    // lists without a local store to know).
    private readonly string _tool;

    // The lint in the fixture store, beside an installed sy11a-test: the rows of the folders beside it run from here.
    private readonly string _storeTool;

    public BuildSandboxPlanGateToolFoldersTests()
    {
        _storeTool = Directory.CreateDirectory(Path.Combine(_root, "store", "sy11a.lint", "1.2.3", "tools", "net10.0", "any")).FullName;
        _ = Directory.CreateDirectory(Path.Combine(_root, "store", "sy11a.test", "0.9.0"));
        _tool = Directory.CreateDirectory(Path.Combine(_root, "repo", "src", "Sy11a.Lint", "bin", "Debug", "net10.0")).FullName;
        RunFrom(_tool);
    }

    public void Dispose()
    {
        AppContext.SetData(BaseDirectoryKey, _baseDirectory);
        Directory.Delete(_root, recursive: true);
    }

    private string Store => Path.Combine(_root, "store");

    private string RunDirectory => Directory.CreateDirectory(Path.Combine(_root, "run")).FullName;

    // The default packages root: not there until the restore plan creates its placeholders (no prepared $HOME: the restore
    // treats it as outside $HOME and binds it writable).
    private string Packages => Path.Combine(_root, "nuget", "packages");

    // A packages root outside $HOME that the rows fill themselves.
    private string OutsidePackages => Path.Combine(_root, "packages");

    // The gate's folders beside the running tool in the fixture store, in the gate's id order (lint, then test).
    private string[] Siblings => [Path.Combine(Store, "sy11a.lint"), Path.Combine(Store, "sy11a.test")];

    // What the plans bind for the default dev build: its tool directory alone.
    private string[] DevBuild => [_tool];

    // #1513: run from the fixture store, which a prepared home makes a known packages root (KnowTheStore), both plans bind
    // the store read-only whole right after the tool directory and ahead of its sibling folders
    // (GateToolDirectories.LocalStoreFolder), unless the temp root lies under /tmp or /run (closed, so exempt).
    private string[] StoreSide => [_storeTool, .. StoreUnlessClosed, .. Siblings];

    private string[] StoreUnlessClosed => GateToolFolderPlans.UnderAClosedTmpfs(_root) ? [] : [Store];

    // #1513: the store is known through the prepared $HOME (KnowTheStore), and the packages root lies outside it.
    [Fact]
    public void BothPlans_BindTheGatesToolFoldersReadOnly_AfterTheToolDirectory()
    {
        RestoreHome home = KnowTheStore();
        Assert.Equal(_storeTool + Path.DirectorySeparatorChar, AppContext.BaseDirectory, StringComparer.Ordinal);
        BuildRequest request = Request();
        string[] gate = StoreSide;

        (BuildSandbox restore, BuildSandbox build) = Plans(request, home);

        Assert.Equal([home.Home, Packages, NetCore, .. gate, .. IdFolders(Packages)], build.ReadOnlyPaths);
        Assert.Equal([home.Home, NetCore, .. gate, .. Placeholders(Packages)], restore.ReadOnlyPaths);
        Assert.DoesNotContain(build.WritablePaths, path => path.StartsWith(Store, StringComparison.Ordinal));
        Assert.DoesNotContain(restore.WritablePaths, path => path.StartsWith(Store, StringComparison.Ordinal));
    }

    // --self-policy runs the lint from the repository's own bin/ and leaves the tool directory out; the folders beside a
    // tool in a store are bound all the same (#1513: the store known through the prepared $HOME).
    [Fact]
    public void SelfPolicy_StillBindsTheGatesToolFolders()
    {
        RestoreHome home = KnowTheStore();
        BuildRequest request = Request(selfPolicy: true);

        BuildSandbox build = BuildSandboxPlan.For(request, RunDirectory, AnyBubblewrap, home);

        Assert.Equal([home.Home, Packages, NetCore, .. StoreUnlessClosed, .. Siblings], build.ReadOnlyPaths);
    }

    // A sibling that holds the run directory: its read-only bind would close a writable root, so the build plan refuses it.
    // #1513: the store above it (known through the prepared $HOME), bound whole now, holds the run directory too and is judged
    // first, so the refusal names the store in the local store's words; under /tmp or /run (the store exempt) it still names
    // the sibling.
    [Fact]
    public void ASiblingHoldingTheRunDirectory_IsRefusedInTheBuildSandboxsWords()
    {
        RestoreHome home = KnowTheStore();
        string sibling = Path.Combine(Store, "sy11a.test");
        string run = Directory.CreateDirectory(Path.Combine(sibling, "run")).FullName;
        string expected = GateToolFolderPlans.UnderAClosedTmpfs(_root)
            ? CoveringRefusal(sibling, run, "the build sandbox")
            : GateToolFolderPlans.LocalStoreCoveringRefusal(Store, run, "the build sandbox");

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.For(Request(), run, AnyBubblewrap, home));

        Assert.Equal(expected, refusal.Message, StringComparer.Ordinal);
    }

    // The MAJOR's scenario: the lint runs from a directory in no local-tool layout of the packages root (a bin/ dev build, or
    // a --tool-path tool whose .store holds only itself), and the packages root outside $HOME holds an installed sy11a-arch.
    // The restore binds that root writable and its sy11a.arch read-only; the build binds it read-only too.
    [Theory]
    [InlineData("bin")]
    [InlineData("global")]
    public void APackagesRootOutsideTheToolsLayout_HasItsGateIdsBoundReadOnly(string layout)
    {
        string packages = OutsidePackages;
        InstallArch(packages);
        string dotStore = Path.Combine(_root, "tools", ".store");
        string tool = layout is "bin"
            ? Path.Combine(_root, "repo", "src", "Sy11a.Lint", "bin", "Debug", "net10.0")
            : Path.Combine(dotStore, "sy11a.lint", "1.2.3", "sy11a.lint", "1.2.3", "tools", "net10.0", "any");
        RunFrom(Directory.CreateDirectory(tool).FullName);
        string[] beside = layout is "bin" ? [] : [.. ToolPathUnlessClosed(Path.Combine(_root, "tools")), Path.Combine(dotStore, "sy11a.lint")];
        string[] gate = [tool, .. beside, Path.Combine(packages, "sy11a.arch")];
        BuildRequest request = Request(packages: packages);

        (BuildSandbox restore, BuildSandbox build) = Plans(request);

        Assert.Contains(packages, restore.WritablePaths, StringComparer.Ordinal);
        Assert.Equal([NetCore, .. gate, .. Placeholders(packages, "sy11a.arch")], restore.ReadOnlyPaths);
        Assert.Equal([packages, NetCore, tool, .. beside, .. IdFolders(packages)], build.ReadOnlyPaths);
    }

    // A local tool run from the packages root itself: both sources name the same id folders, and each is bound once. #1513:
    // the store is the packages root, so it gets no whole-store bind (the build binds it read-only, the restore its ids).
    [Fact]
    public void AToolInThePackagesRoot_BindsEachGateIdOnce()
    {
        RunFrom(_storeTool);
        BuildRequest request = Request(packages: Store);
        string[] gate = [_storeTool, .. Siblings];

        (BuildSandbox restore, BuildSandbox build) = Plans(request);

        Assert.Equal([NetCore, .. gate, .. Placeholders(Store, "sy11a.lint", "sy11a.test")], restore.ReadOnlyPaths);
        Assert.Equal([Store, NetCore, _storeTool, .. IdFolders(Store)], build.ReadOnlyPaths);
    }

    // The review minor's scenario: a prepared $HOME, and a packages root that holds an installed sy11a-arch. Under that home
    // (a .nuget there, no writable home root) the restore never binds the root writable and the read-only $HOME covers its ids,
    // so neither plan names them and the restore creates no placeholder (#1506); outside it the restore binds the root
    // writable, binds its sy11a.arch and a placeholder for each other id, and the build, made after it, binds every id.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APreparedHome_BindsThePackagesRootsGateIdsOnlyOutsideIt(bool underHome)
    {
        string homeDirectory = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;
        string packages = underHome ? Path.Combine(homeDirectory, ".nuget", "packages") : OutsidePackages;
        InstallArch(packages);
        RestoreHome home = new(homeDirectory, []);
        string[] beside = DevBuild;
        string[] restoreGate = underHome ? beside : [.. beside, .. ArchThenPlaceholders(packages)];
        string[] buildGate = underHome ? beside : [.. beside, .. IdFolders(packages)];
        BuildRequest request = Request(packages: packages);

        (BuildSandbox restore, BuildSandbox build) = Plans(request, home);

        Assert.Equal([homeDirectory, NetCore, .. restoreGate], restore.ReadOnlyPaths);
        Assert.Equal([homeDirectory, packages, NetCore, .. buildGate], build.ReadOnlyPaths);
        if (underHome)
        {
            Assert.DoesNotContain(packages, restore.WritablePaths, StringComparer.Ordinal);
            Assert.All(Placeholders(packages, "sy11a.arch"), folder => Assert.False(Path.Exists(folder)));
        }
        else
        {
            Assert.Contains(packages, restore.WritablePaths, StringComparer.Ordinal);
        }
    }

    // The security review's scenario: a NUGET_PACKAGES under the prepared $HOME, kept as its configured writable home root,
    // holds an installed sy11a-arch. The restore binds that root writable, so it binds its sy11a.arch read-only after the
    // tool folders (the read-only stage comes after the writable one, so the narrower bind wins). The build drops the
    // writable home roots and binds the packages root itself read-only, which covers the id, so it names none.
    [Fact]
    public void APackagesRootUnderAWritableHomeRoot_HasItsGateIdsBoundReadOnlyInTheRestore()
    {
        string homeDirectory = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;
        string packages = Path.Combine(homeDirectory, "nuget-packages");
        InstallArch(packages);
        RestoreHome home = new(homeDirectory, [], WritableHomeRoots: [packages]);
        string[] beside = DevBuild;
        BuildRequest request = Request(packages: packages);

        (BuildSandbox restore, BuildSandbox build) = Plans(request, home);

        Assert.Contains(packages, restore.WritablePaths, StringComparer.Ordinal);
        AssertArchThenPlaceholdersBound(restore, homeDirectory, beside, packages);
        Assert.Equal([homeDirectory, packages, NetCore, .. beside], build.ReadOnlyPaths);
        Assert.DoesNotContain(packages, build.WritablePaths, StringComparer.Ordinal);
    }

    // The delta review's scenario: the repository lies under the prepared $HOME and its packages root inside it
    // (`~/src/repo/.packages`, a NUGET_PACKAGES or the repository's globalPackagesFolder), no writable home root. The restore
    // binds the repository writable, which reaches the root, so both plans bind its sy11a.arch read-only after the tool
    // folders; the build's is redundant inside its own read-only packages root.
    [Fact]
    public void APackagesRootInsideTheRepositoryUnderHome_HasItsGateIdsBoundReadOnly()
    {
        (RestoreHome home, string repository, string packages) = ARepositoryUnderHome();
        string homeDirectory = home.Home;
        string[] beside = DevBuild;
        BuildRequest request = Request(packages: packages, repository: repository);

        (BuildSandbox restore, BuildSandbox build) = Plans(request, home);

        Assert.Contains(repository, restore.WritablePaths, StringComparer.Ordinal);
        Assert.DoesNotContain(packages, restore.WritablePaths, StringComparer.Ordinal);
        AssertArchThenPlaceholdersBound(restore, homeDirectory, beside, packages);
        Assert.Equal([homeDirectory, packages, NetCore, .. beside, .. IdFolders(packages)], build.ReadOnlyPaths);
    }

    // The same layout reached through a link: the packages root is spelled `~/nuget-packages`, a link to the repository's
    // `.packages`, so its spelling lies under no writable root and only the real-path comparison sees the repository reach
    // it. The ids are bound by their real path (GateToolDirectories resolves the store first). The repository itself cannot
    // be the linked side: the plan refuses a repository that does not resolve as spelled (RequireBoundRootsSpelling). Only
    // the restore is planned: the build binds the linked packages root read-only under $HOME, which the M-2 link walk refuses.
    // #1506's follow-up: RestoreHomeBinds.Prepare holds that root to its own spelling and refuses the link (#1409), so the
    // plan adds no placeholder for it and the run keeps that refusal; the installed sy11a.arch is still bound at its real path.
    [Fact]
    public void APackagesRootLinkedIntoTheRepository_HasItsGateIdsBoundReadOnlyInTheRestore()
    {
        (RestoreHome home, string repository, string realPackages) = ARepositoryUnderHome();
        string homeDirectory = home.Home;
        string packages = Path.Combine(homeDirectory, "nuget-packages");
        _ = Directory.CreateSymbolicLink(packages, realPackages);
        string[] beside = DevBuild;
        BuildRequest request = Request(packages: packages, repository: repository);

        BuildSandbox restore = Restore(request, home);

        Assert.DoesNotContain(packages, restore.WritablePaths, StringComparer.Ordinal);
        Assert.Equal([homeDirectory, NetCore, .. beside, Path.Combine(realPackages, "sy11a.arch")], restore.ReadOnlyPaths);
        Assert.All(Placeholders(realPackages, "sy11a.arch"), folder => Assert.False(Path.Exists(folder)));
    }

    // #1506's follow-up: a warm ~/.nuget whose packages folder is a link to a folder outside $HOME. No writable root of the
    // plan reaches it, but `--dev-bind / /` leaves that real path writable, so the restore binds its installed sy11a.arch and a
    // placeholder for each other id at the real path, created empty. The ~/.nuget throwaway path is not held to its spelling,
    // so no refusal precedes. The target is a folder of the class's temp root, which the rule excludes under /tmp and /run:
    // the row runs where TMPDIR lies elsewhere (local-ci and the nightly: ~/.cache/sy11a-ci/tmp, outside the fake home).
    [Fact]
    public void AWarmNuGetWhosePackagesLinkOutsideTheHome_HasItsGateIdsBoundAtTheRealPath()
    {
        SkipWhenTheTempRootIsClosed();
        string target = OutsidePackages;
        (RestoreHome home, string packages) = AWarmNuGetLinkedTo(target);

        BuildSandbox restore = Restore(Request(packages: packages), home);

        Assert.DoesNotContain(packages, restore.WritablePaths, StringComparer.Ordinal);
        Assert.Equal([home.Home, NetCore, .. DevBuild, .. ArchThenPlaceholders(target)], restore.ReadOnlyPaths);
        Assert.All(Placeholders(target, "sy11a.arch"), folder => Assert.Empty(Directory.EnumerateFileSystemEntries(folder)));
    }

    // The same link into /tmp, which every sandbox closes with a tmpfs: a write there never reaches the real folder, so the
    // root is not reached, and the restore binds none of its ids and creates nothing there.
    [Fact]
    public void AWarmNuGetWhosePackagesLinkUnderTmp_IsNotReached()
    {
        string target = Path.Combine("/tmp", Path.GetFileName(_root) + "-packages");
        try
        {
            (RestoreHome home, string packages) = AWarmNuGetLinkedTo(target);

            BuildSandbox restore = Restore(Request(packages: packages), home);

            Assert.Equal([home.Home, NetCore, .. DevBuild], restore.ReadOnlyPaths);
            Assert.All(Placeholders(target, "sy11a.arch"), folder => Assert.False(Path.Exists(folder)));
        }
        finally
        {
            DeleteWhenThere(target);
        }
    }

    // #1506: before the restore is planned no placeholder is there; after it each absent id is an empty folder, and the
    // installed sy11a.arch is left as it was.
    [Fact]
    public void ThePlaceholders_AreEmptyFoldersTheRestorePlanCreates()
    {
        string packages = OutsidePackages;
        InstallArch(packages);
        string[] placeholders = Placeholders(packages, "sy11a.arch");
        Assert.All(placeholders, folder => Assert.False(Path.Exists(folder)));

        BuildSandbox restore = Restore(Request(packages: packages));

        Assert.Equal([NetCore, .. DevBuild, .. ArchThenPlaceholders(packages)], restore.ReadOnlyPaths);
        Assert.All(placeholders, folder => Assert.Empty(Directory.EnumerateFileSystemEntries(folder)));
        Assert.True(Directory.Exists(Path.Combine(packages, "sy11a.arch", "1.2.3", "tools")));
    }

    // A working directory at or inside an absent id: the placeholder's read-only bind would close that writable root, so the
    // restore plan refuses it, before it creates any placeholder.
    [Theory]
    [InlineData("")]
    [InlineData("src")]
    public void AnAbsentGateIdHoldingTheWorkingDirectory_IsRefused(string below)
    {
        string placeholder = Path.Combine(Packages, "sy11a.docs");
        string workingDirectory = below is { Length: 0 } ? placeholder : Path.Combine(placeholder, below);
        BuildRequest request = Request() with { BuildWorkingDirectory = workingDirectory };

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => Restore(request));

        Assert.Equal(CoveringRefusal(placeholder, workingDirectory, "the restore sandbox"), refusal.Message, StringComparer.Ordinal);
        Assert.False(Path.Exists(Path.Combine(Packages, "sy11a.lint")));
    }

    // A packages root the gate cannot write: the first placeholder cannot be created, and the restore plan refuses rather
    // than leave the id unbound.
    [Fact]
    public void APackagesRootTheGateCannotWrite_IsRefusedForTheFirstPlaceholder()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "file modes do not deny a privileged user");
        string packages = OutsidePackages;
        InstallArch(packages);
        UnixFileMode mode = File.GetUnixFileMode(packages);
        File.SetUnixFileMode(packages, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => Restore(Request(packages: packages)));

            Assert.StartsWith($"the gate's tool folder placeholder {Path.Combine(packages, "sy11a.lint")} cannot be created: ", refusal.Message, StringComparison.Ordinal);
            Assert.EndsWith("the restore sandbox binds it read-only so the restore cannot plant a gate tool there (decision 0009, #1506)", refusal.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(packages, mode);
        }
    }

    // A dangling link at an id is an entry, never a placeholder: the link refusal names it, before the plan creates any
    // placeholder.
    [Fact]
    public void ADanglingLinkAtAGateId_IsRefusedAsALink_BeforeAnyPlaceholder()
    {
        string packages = OutsidePackages;
        string link = Path.Combine(packages, "sy11a.docs");
        string gone = Path.Combine(_root, "gone");
        _ = Directory.CreateDirectory(packages);
        _ = Directory.CreateSymbolicLink(link, gone);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => Restore(Request(packages: packages)));

        Assert.Equal(
            $"the gate's tool folder {link} is reached through a link ({gone}); the restore sandbox binds it read-only by its spelling, which the link could carry elsewhere, so it cannot keep the gate's tools read-only (decision 0009, #1369 S3)",
            refusal.Message);
        Assert.False(Path.Exists(Path.Combine(packages, "sy11a.lint")));
    }

    // A regular file at an id is an entry too: it is bound read-only as it is, among the ids that are there, and the other
    // ids get their placeholders after it.
    [Fact]
    public void ARegularFileAtAGateId_IsBoundAsItIsAndGetsNoPlaceholder()
    {
        string packages = OutsidePackages;
        string file = Path.Combine(packages, "sy11a.git");
        _ = Directory.CreateDirectory(packages);
        File.WriteAllText(file, "not a tool");

        BuildSandbox restore = Restore(Request(packages: packages));

        Assert.Equal([NetCore, .. DevBuild, file, .. Placeholders(packages, "sy11a.git")], restore.ReadOnlyPaths);
        Assert.Equal("not a tool", File.ReadAllText(file));
    }

    // #1506: with the packages root outside the home both plans name the running tool's store and the packages root
    // (reached: the restore binds it writable), by real path, in that order. #1513: the store is known through the prepared
    // $HOME (the row ran with no prepared $HOME before, where the store is now no root the run knows).
    [Fact]
    public void GateStores_APackagesRootOutsideTheHome_AreTheToolsStoreAndThePackagesRoot()
    {
        SkipWhenTheTempRootIsClosed();
        RestoreHome home = KnowTheStore();

        (BuildSandbox restore, BuildSandbox build) = Plans(Request(), home);

        Assert.Equal([Store, Packages], restore.GateStores);
        Assert.Equal([Store, Packages], build.GateStores);
    }

    // A bin/ dev build has no store of its own: the packages root alone.
    [Fact]
    public void GateStores_ADevBuildFromBin_AreThePackagesRootAlone()
    {
        SkipWhenTheTempRootIsClosed();
        string packages = OutsidePackages;
        InstallArch(packages);
        RunFrom(Directory.CreateDirectory(Path.Combine(_root, "repo", "src", "Sy11a.Lint", "bin", "Debug", "net10.0")).FullName);

        (BuildSandbox restore, BuildSandbox build) = Plans(Request(packages: packages));

        Assert.Equal([packages], restore.GateStores);
        Assert.Equal([packages], build.GateStores);
    }

    // A local tool run from the packages root itself: one store, named once.
    [Fact]
    public void GateStores_AToolInThePackagesRoot_NameTheStoreOnce()
    {
        SkipWhenTheTempRootIsClosed();
        RunFrom(_storeTool);

        (BuildSandbox restore, BuildSandbox build) = Plans(Request(packages: Store));

        Assert.Equal([Store], restore.GateStores);
        Assert.Equal([Store], build.GateStores);
    }

    // #1513: both plans over a prepared $HOME whose ~/.nuget/packages knows `store`, with sy11a.arch installed in the request's
    // packages root under that home.
    private (BuildSandbox Restore, BuildSandbox Build) PlansOverAHomeKnowing(string store)
    {
        (RestoreHome home, BuildRequest request) = GateToolFolderPlans.APreparedHomeKnowing(Path.Combine(_root, "home"), store);
        InstallArch(request.Trust.PackagesRoot);
        return Plans(request, home);
    }

    // A packages root under the prepared $HOME that no writable root reaches: its ids are not bound, so it is no gate store;
    // the tool's store outside the home (#1513: known through the home's ~/.nuget/packages) stays.
    [Fact]
    public void GateStores_APackagesRootUnderThePreparedHome_IsLeftOut()
    {
        SkipWhenTheTempRootIsClosed();
        RunFrom(_storeTool);

        (BuildSandbox restore, BuildSandbox build) = PlansOverAHomeKnowing(Store);

        Assert.Equal([Store], restore.GateStores);
        Assert.Equal([Store], build.GateStores);
    }

    // A tool store under /tmp, which every sandbox closes with a tmpfs, needs no pinning; with the packages root under the
    // prepared $HOME (not reached) no store is left, and GateStores is null. #1513: the /tmp store is known through the home's
    // ~/.nuget/packages (an unknown one is refused, closed or not).
    [Fact]
    public void GateStores_AToolStoreUnderTmp_IsLeftOut_AndNoneLeftIsNull()
    {
        string tmpStore = Path.Combine("/tmp", Path.GetFileName(_root) + "-store");
        try
        {
            RunFrom(Directory.CreateDirectory(Path.Combine(tmpStore, "sy11a.lint", "1.2.3", "tools", "net10.0", "any")).FullName);

            (BuildSandbox restore, BuildSandbox build) = PlansOverAHomeKnowing(tmpStore);

            Assert.Null(restore.GateStores);
            Assert.Null(build.GateStores);
        }
        finally
        {
            DeleteWhenThere(tmpStore);
        }
    }

    // #1506 (minor 2): the retry reuses the restore plan; a placeholder of its own read-only list that the first attempt
    // removed is refused before the retry, by name (the recomputed read-only list alone would only list it again).
    [Fact]
    public void Recheck_WithThePlanAfterAPlaceholderWasRemoved_IsRefused()
    {
        (RestoreHome home, BuildRequest request, BuildSandbox restore) = ARestorePlanInTheRepository();
        string placeholder = Path.Combine(request.Trust.PackagesRoot, "sy11a.docs");
        Assert.Contains(placeholder, restore.ReadOnlyPaths, StringComparer.Ordinal);
        Directory.Delete(placeholder);

        AssertRecheckRefused(
            () => RestoreHomeBinds.RecheckBeforeRetry(request, RunDirectory, home, restore),
            "before the restore's retry: ",
            $"the gate's tool folder {placeholder} the plan binds read-only is gone before the restore's retry; the restore sandbox cannot keep the gate's tools read-only (decision 0009, #1506)");
    }

    // A placeholder swapped for a link to a folder elsewhere is refused as a link, naming its target.
    [Fact]
    public void Recheck_WithThePlanAfterAPlaceholderBecameALink_IsRefused()
    {
        (RestoreHome home, BuildRequest request, BuildSandbox restore) = ARestorePlanInTheRepository();
        string placeholder = Path.Combine(request.Trust.PackagesRoot, "sy11a.git");
        string elsewhere = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        Directory.Delete(placeholder);
        _ = Directory.CreateSymbolicLink(placeholder, elsewhere);

        AssertRecheckRefused(
            () => RestoreHomeBinds.RecheckBeforeNextGraphRead(request, RunDirectory, home, restore),
            "before the next graph read: ",
            $"the gate's tool folder {placeholder} is reached through a link ({elsewhere}); the restore sandbox binds it read-only by its spelling, which the link could carry elsewhere, so it cannot keep the gate's tools read-only (decision 0009, #1369 S3)");
    }

    // The guard: the plan's gate id folders all in place, the recheck with the plan passes.
    [Fact]
    public void Recheck_WithThePlanAndNothingChanged_Passes()
    {
        (RestoreHome home, BuildRequest request, BuildSandbox restore) = ARestorePlanInTheRepository();

        RestoreHomeBinds.RecheckBeforeRetry(request, RunDirectory, home, restore);

        Assert.All(Placeholders(request.Trust.PackagesRoot, "sy11a.arch"), folder => Assert.True(Directory.Exists(folder), folder));
    }

    // The recheck refuses: its message starts with the recheck's `prefix`, and the inner refusal is exactly `inner`.
    private static void AssertRecheckRefused(Action recheck, string prefix, string inner)
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(recheck);
        Assert.Equal(inner, refusal.InnerException?.Message);
        Assert.StartsWith(prefix, refusal.Message, StringComparison.Ordinal);
    }

    // The delta review's layout (ARepositoryUnderHome) planned for the restore: the repository's packages root is reached,
    // so the plan binds its sy11a.arch and creates a placeholder for every other id.
    private (RestoreHome Home, BuildRequest Request, BuildSandbox Restore) ARestorePlanInTheRepository()
    {
        (RestoreHome home, string repository, string packages) = ARepositoryUnderHome();
        BuildRequest request = Request(packages: packages, repository: repository);
        BuildSandbox restore = Restore(request, home);
        Assert.Equal([home.Home, NetCore, .. DevBuild, .. ArchThenPlaceholders(packages)], restore.ReadOnlyPaths);
        return (home, request, restore);
    }

    // #1513: runs the lint from the fixture store and answers a prepared $HOME whose ~/.nuget/packages links to that store, so
    // the store is a packages root the run knows (GateToolFolderPlans.KnownThroughTheHome); the request's packages root stays
    // the separate Packages folder.
    // The default packages root is created first, a real empty directory: under a prepared $HOME the plans pin the packages
    // root (RunTreeClosure), and a missing one is refused as not pinnable. Empty, it holds no gate id, so the lists keep
    // every id folder as a placeholder (restore) or a bind (build).
    private RestoreHome KnowTheStore()
    {
        _ = Directory.CreateDirectory(Packages);
        RunFrom(_storeTool);
        return GateToolFolderPlans.KnownThroughTheHome(Path.Combine(_root, "home"), Store);
    }

    // The rows whose stores lie in the class's temp root: the plans leave out a store under /tmp or /run, which the sandbox
    // closes, so they run where TMPDIR lies elsewhere (local-ci and the nightly: ~/.cache/sy11a-ci/tmp).
    private void SkipWhenTheTempRootIsClosed() => GateToolFolderPlans.SkipWhenClosed(_root);

    // #1510: the `<path>` of a --tool-path layout in the class's temp root, which the plans bind read-only as a whole unless
    // the temp root lies under /tmp or /run (closed, so exempt).
    private string[] ToolPathUnlessClosed(string toolPath) => GateToolFolderPlans.UnderAClosedTmpfs(_root) ? [] : [toolPath];

    // The refusal of a gate folder that is or contains the writable root `writable`, in `sandboxSubject`'s words.
    private static string CoveringRefusal(string folder, string writable, string sandboxSubject) =>
        $"the gate's tool folder {folder} is or contains the writable root {writable}; {sandboxSubject} cannot keep the gate's tools read-only without closing that root (decision 0009, #1369 S3)";

    // An installed sy11a-arch in `packages`, as a local tool (`<packages>/sy11a.arch/<ver>/tools/<tfm>/any`).
    private static void InstallArch(string packages) => _ = Directory.CreateDirectory(Path.Combine(packages, "sy11a.arch", "1.2.3", "tools", "net10.0", "any"));

    // The delta review's layout on disk: a prepared $HOME with no writable home root, a repository under it
    // (`~/src/repo`, its `src` the working directory) and its packages root `<repo>/.packages` holding an installed
    // sy11a-arch, all by real path.
    private (RestoreHome Home, string Repository, string Packages) ARepositoryUnderHome()
    {
        string homeDirectory = Path.Combine(_root, "home");
        string repository = Path.Combine(homeDirectory, "src", "repo");
        string packages = Path.Combine(repository, ".packages");
        _ = Directory.CreateDirectory(Path.Combine(repository, "src"));
        InstallArch(packages);
        return (new RestoreHome(homeDirectory, []), repository, packages);
    }

    // A prepared $HOME with a warm-looking ~/.nuget whose `packages` is a link to `target`, a folder holding an installed
    // sy11a-arch; the packages root as the run spells it (through the link).
    private (RestoreHome Home, string Packages) AWarmNuGetLinkedTo(string target)
    {
        string packages = Path.Combine(_root, "home", ".nuget", "packages");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(packages)!);
        InstallArch(target);
        _ = Directory.CreateSymbolicLink(packages, target);
        return (new RestoreHome(Path.Combine(_root, "home"), []), packages);
    }

    // The restore plan and the build plan of `request` (over `home`, when the run prepared one), in the run's order: the
    // restore creates the placeholders the build then finds.
    private (BuildSandbox Restore, BuildSandbox Build) Plans(BuildRequest request, RestoreHome? home = null) =>
        GateToolFolderPlans.Plans(request, RunDirectory, home);

    // The restore plan of `request` (over `home`, when the run prepared one).
    private BuildSandbox Restore(BuildRequest request, RestoreHome? home = null) => GateToolFolderPlans.Restore(request, RunDirectory, home);

    // #1506: the restore's placeholders in `packages` (its real path): each gate id but the `installed` ones, in id order.
    private static string[] Placeholders(string packages, params string[] installed) => GateToolFolderPlans.IdFolders(packages, installed);

    // Every gate id folder in `packages`, in id order: what a plan made after the restore's placeholders binds.
    private static string[] IdFolders(string packages) => Placeholders(packages);

    // The restore's read-only list over the prepared `home`: the home, the runtime, the tool folders `beside`, then the
    // installed sy11a.arch of `packages` and the placeholders for every other id.
    private static void AssertArchThenPlaceholdersBound(BuildSandbox restore, string home, string[] beside, string packages) =>
        Assert.Equal([home, NetCore, .. beside, .. ArchThenPlaceholders(packages)], restore.ReadOnlyPaths);

    // The installed sy11a.arch of `packages`, then the restore's placeholders for every other id.
    private static string[] ArchThenPlaceholders(string packages) => [Path.Combine(packages, "sy11a.arch"), .. Placeholders(packages, "sy11a.arch")];

    // Removes `folder` and its tree, when there is one.
    private static void DeleteWhenThere(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        Directory.Delete(folder, recursive: true);
    }

    // Points AppContext.BaseDirectory at `toolDirectory`, the way the running lint reports it (a trailing separator).
    private static void RunFrom(string toolDirectory) => GateToolFolderPlans.RunFrom(toolDirectory);

    // `repository` defaults to the fixed /work/repo; a row that needs the repository on disk (under a prepared $HOME) names its
    // own, and the target, the targets and the working directory (`<repository>/src`) follow it.
    // `packages` defaults to Packages.
    private BuildRequest Request(bool selfPolicy = false, string? packages = null, string repository = GateToolFolderPlans.Repo) =>
        GateToolFolderPlans.Request(packages ?? Packages, repository, selfPolicy);
}
