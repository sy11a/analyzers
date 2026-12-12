using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1513: the lint's restore and build plans (<see cref="BuildSandboxPlan"/>) run from a local layout
/// (<c>&lt;store&gt;/sy11a.lint/&lt;ver&gt;/tools/&lt;tfm&gt;/any</c>) whose store is not the packages root but a packages root
/// the run knows (HostPackagesRoot.KnownRoots: NUGET_PACKAGES or <c>&lt;home&gt;/.nuget/packages</c>; a local tool restored with
/// another NUGET_PACKAGES) bind that store read-only as a whole (GateToolDirectories.LocalStoreFolder), right after the tool
/// directory and ahead of its <c>&lt;store&gt;/&lt;id&gt;</c> folders, so a gate id absent from it cannot be created there: in
/// <see cref="BuildSandboxPlan.ForRestore"/>, <see cref="BuildSandboxPlan.For"/> and the restore list the writable-home-root
/// refusals judge (RestoreReadOnlyPaths). The rows make the store known through the prepared <c>$HOME</c>: its
/// <c>.nuget/packages</c> is the store or a link to it (GateToolFolderPlans.KnownThroughTheHome; no process-wide
/// NUGET_PACKAGES), and the packages root is <c>&lt;home&gt;/packages</c>. Under that <c>$HOME</c> a known store is bound only
/// inside a writable root of the plan (the repository); elsewhere in <c>$HOME</c> the read-only <c>$HOME</c> holds it, and a
/// known store under /tmp needs none. The gate stores stay the store alone. A store that is the packages root gets none
/// (<see cref="BuildSandboxPlanGateToolFoldersTests.AToolInThePackagesRoot_BindsEachGateIdOnce"/>), nor do a <c>bin/</c> build
/// and a <c>--tool-path</c> layout (the exact lists of <see cref="BuildSandboxPlanGateToolFoldersTests"/> and
/// <see cref="BuildSandboxPlanToolPathFolderTests"/>). Refused by both plans, each in its own words, before the restore creates
/// its placeholders: a known store that contains <c>$HOME</c> or the repository (in the local store's words), and a store that
/// is no packages root the run knows, with no prepared <c>$HOME</c> or under the read-only one (its text names the known roots,
/// the process's NUGET_PACKAGES and profile included, so it holds whatever the run's environment is). The follow-up review's
/// m-a, m-b on #1510 (531e050d4): a <c>--tool-path</c> layout run as <c>dotnet &lt;dll&gt;</c> whose <c>.store/sy11a.lint</c>
/// links out of its names reads as a local layout whose store no run knows, and both plans refuse it with nothing created. The
/// plans read the tool directory from <see cref="AppContext.BaseDirectory"/>, so the class shares
/// <see cref="BuildSandboxPlanGateToolFoldersTests"/>' serial collection. A temp root under /tmp or /run (a store there is
/// exempt) skips the rows that need one in it; local-ci's TMPDIR does not lie there. Vacuity: the binding rows and the
/// refusal rows of a known store fail on c7ee5b99b (the first fix's parent), which bound only the
/// <c>&lt;store&gt;/&lt;id&gt;</c> folders and refused none of these; the unknown-store and m-a rows fail on 71fe48d49 (the
/// parent of the known-root fix), which bound such a store whole; the not-listed rows under the prepared home and /tmp guard
/// what both already did.
/// </summary>
[Collection(BuildSandboxPlanGateToolFoldersTests.SerialName)]
[UnsupportedOSPlatform("windows")]
public sealed class BuildSandboxPlanLocalStoreFolderTests : IDisposable
{
    private const string NetCore = GateToolFolderPlans.NetCore;

    private const string ContainsHome = "contains $HOME";

    private const string AboveTheRepository = "above the repository";

    private const string UnknownWithNoHome = "unknown, no prepared $HOME";

    private const string UnknownUnderTheHome = "unknown, under the read-only $HOME";

    private const string LinkedOutOfItsNames = "a tool-path layout linked out of its names";

    private readonly string _root = PathHelper.ResolveFinal(Directory.CreateTempSubdirectory("sy11a-local-store-folder-").FullName)!;

    private readonly object? _baseDirectory = AppContext.GetData(GateToolFolderPlans.BaseDirectoryKey);

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        AppContext.SetData(GateToolFolderPlans.BaseDirectoryKey, _baseDirectory);
    }

    private string HomeFolder => Path.Combine(_root, "home");

    // The packages root outside any home: the restore binds it writable and creates its placeholders.
    private string Packages => Path.Combine(_root, "nuget", "packages");

    private string RunDirectory => Directory.CreateDirectory(Path.Combine(_root, "run")).FullName;

    // The lint's tool directory in the local layout of `store`, spelled (not created).
    internal static string LintIn(string store) => Path.Combine(store, "sy11a.lint", "1.0.0", "tools", "net10.0", "any");

    // The read-only tail the plans bind for the lint at `tool` in `store`: the tool directory, the store when `listed`, then
    // the store's sy11a.lint folder.
    private static string[] GateTail(string tool, string store, bool listed = true) =>
        listed ? [tool, store, Path.Combine(store, "sy11a.lint")] : [tool, Path.Combine(store, "sy11a.lint")];

    // The lint runs from its tool directory in `store`, created; answers the read-only tail of GateTail.
    private static string[] RunFromStore(string store, bool listed = true)
    {
        string tool = Directory.CreateDirectory(LintIn(store)).FullName;
        GateToolFolderPlans.RunFrom(tool);
        return GateTail(tool, store, listed);
    }

    // A known local store outside the prepared $HOME, not the packages root: the store follows the tool directory in both
    // plans and in the restore list the writable-home-root refusals judge; the gate stores are the store alone.
    [Fact]
    public void AKnownStoreOutsideThePreparedHome_IsBoundReadOnly_RightAfterTheToolDirectory()
    {
        GateToolFolderPlans.SkipWhenClosed(_root);
        string store = Path.Combine(_root, "opt", "store");
        string[] gate = RunFromStore(store);
        (RestoreHome home, BuildRequest request) = GateToolFolderPlans.APreparedHomeKnowing(HomeFolder, store);

        (BuildSandbox restore, BuildSandbox build) = GateToolFolderPlans.PlansBindingUnderTheHome(home, request, RunDirectory, gate);

        Assert.Equal([home.Home, NetCore, .. gate], BuildSandboxPlan.RestoreReadOnlyPaths(request, RunDirectory, home), StringComparer.Ordinal);
        Assert.DoesNotContain(store, restore.WritablePaths, StringComparer.Ordinal);
        Assert.Equal([store], restore.GateStores, StringComparer.Ordinal);
        Assert.Equal([store], build.GateStores, StringComparer.Ordinal);
    }

    // Under the prepared $HOME: the home's own ~/.nuget/packages is held by the read-only $HOME bind, and no plan names it; a
    // known store inside the repository (a writable root of both plans, linked from ~/.nuget/packages) is bound.
    [Theory]
    [InlineData(".nuget/packages", false)]
    [InlineData("src/repo/.local-tools", true)]
    public void UnderThePreparedHome_AKnownStoreIsBoundOnlyInsideAWritableRoot(string relative, bool listed)
    {
        GateToolFolderPlans.SkipWhenClosed(_root);
        string store = Path.Combine(HomeFolder, relative);
        (RestoreHome home, BuildRequest request) = GateToolFolderPlans.APreparedHomeKnowing(HomeFolder, store, Path.Combine(HomeFolder, "src", "repo"));
        _ = Directory.CreateDirectory(request.BuildWorkingDirectory);
        string[] gate = RunFromStore(store, listed);

        _ = GateToolFolderPlans.PlansBindingUnderTheHome(home, request, RunDirectory, gate);
    }

    // A known store under /tmp, which every sandbox closes with a tmpfs: no plan names it, only its sy11a.lint folder after
    // the tool.
    [Fact]
    public void AKnownStoreUnderTmp_IsNotBound()
    {
        string store = Path.Combine("/tmp", Path.GetFileName(_root) + "-store");
        string[] gate = RunFromStore(store, listed: false);
        try
        {
            (RestoreHome home, BuildRequest request) = GateToolFolderPlans.APreparedHomeKnowing(HomeFolder, store);

            _ = GateToolFolderPlans.PlansBindingUnderTheHome(home, request, RunDirectory, gate);
        }
        finally
        {
            Directory.Delete(store, recursive: true);
        }
    }

    // A store neither plan can bind: each refuses it in its own words, and the restore creates none of its placeholders.
    [Theory]
    [InlineData(ContainsHome)]
    [InlineData(AboveTheRepository)]
    [InlineData(UnknownWithNoHome)]
    [InlineData(UnknownUnderTheHome)]
    [InlineData(LinkedOutOfItsNames)]
    public void ALocalStoreThePlansCannotBind_IsRefusedByBoth_AndTheRestoreCreatesNothing(string shape)
    {
        GateToolFolderPlans.SkipWhenClosed(_root);
        (RestoreHome? home, BuildRequest request, Func<string, string> refusal) = shape switch
        {
            ContainsHome => AboveTheHome(),
            AboveTheRepository => AboveARepository(),
            UnknownWithNoHome => UnknownStore(),
            UnknownUnderTheHome => UnknownStoreUnderTheHome(),
            _ => AToolPathLayoutLinkedOutOfItsNames(),
        };

        GateToolFolderPlans.AssertRefusedByBoth(request, RunDirectory, home, refusal, request.Trust.PackagesRoot);
    }

    // The store is the class's root, known through the prepared $HOME it holds: refused in the local store's words.
    private (RestoreHome? Home, BuildRequest Request, Func<string, string> Refusal) AboveTheHome()
    {
        _ = RunFromStore(_root);
        RestoreHome home = GateToolFolderPlans.KnownThroughTheHome(HomeFolder, _root);
        return (home, GateToolFolderPlans.Request(Packages), subject =>
            $"the gate's local tool store {_root} is or contains $HOME ({home.Home}); {subject} cannot bind it read-only to keep the gate's tool folders in it read-only without covering $HOME (decision 0009, #1513)");
    }

    // The store is `<root>/work`, known through the prepared $HOME, which holds the repository `<root>/work/repo`, the plans'
    // first writable root: refused in the local store's words.
    private (RestoreHome? Home, BuildRequest Request, Func<string, string> Refusal) AboveARepository()
    {
        string store = Path.Combine(_root, "work");
        _ = RunFromStore(store);
        string repository = Path.Combine(store, "repo");
        RestoreHome home = GateToolFolderPlans.KnownThroughTheHome(HomeFolder, store);
        return (home, GateToolFolderPlans.Request(Packages, repository), subject => GateToolFolderPlans.LocalStoreCoveringRefusal(store, repository, subject));
    }

    // The store `<root>/opt/store` with no prepared $HOME: the run knows the packages root, its NUGET_PACKAGES and the profile's
    // ~/.nuget/packages, none of them the store.
    private (RestoreHome? Home, BuildRequest Request, Func<string, string> Refusal) UnknownStore()
    {
        string store = Path.Combine(_root, "opt", "store");
        _ = RunFromStore(store);
        return (null, GateToolFolderPlans.Request(Packages), GateToolFolderPlans.UnknownStoreRefusal(store, Packages, home: null));
    }

    // The store `<home>/apps/store` under the prepared $HOME, whose ~/.nuget/packages is the packages root: refused although
    // the read-only $HOME would hold it.
    private (RestoreHome? Home, BuildRequest Request, Func<string, string> Refusal) UnknownStoreUnderTheHome()
    {
        (RestoreHome home, BuildRequest request) = GateToolFolderPlans.APreparedHome(HomeFolder);
        string store = Path.Combine(home.Home, "apps", "store");
        _ = RunFromStore(store);
        return (home, request, GateToolFolderPlans.UnknownStoreRefusal(store, request.Trust.PackagesRoot, home.Home));
    }

    // m-a, m-b (#1510's follow-up review): a --tool-path layout `<root>/tools` run as `dotnet <dll>` (no launcher check) whose
    // `.store/sy11a.lint` is a link to `<root>/elsewhere/x`, a folder that does not repeat the id: the real tool directory has
    // the local layout, and its store `<root>/elsewhere/x/1.0.0` is no packages root the run knows.
    private (RestoreHome? Home, BuildRequest Request, Func<string, string> Refusal) AToolPathLayoutLinkedOutOfItsNames()
    {
        string toolPath = Path.Combine(_root, "tools");
        string target = Path.Combine(_root, "elsewhere", "x");
        string store = Path.Combine(target, "1.0.0");
        _ = Directory.CreateDirectory(LintIn(store));
        string link = Path.Combine(Directory.CreateDirectory(Path.Combine(toolPath, ".store")).FullName, "sy11a.lint");
        _ = Directory.CreateSymbolicLink(link, target);
        GateToolFolderPlans.RunFrom(BuildSandboxPlanToolPathFolderTests.LintUnder(toolPath));
        return (null, GateToolFolderPlans.Request(Packages), GateToolFolderPlans.UnknownStoreRefusal(store, Packages, home: null));
    }
}
