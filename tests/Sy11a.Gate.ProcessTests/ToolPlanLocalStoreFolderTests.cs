using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1513: sy11a-arch's two tool sandboxes (<see cref="ToolRestoreSandbox"/>, <see cref="ToolLoadSandbox"/>) run from a local
/// layout (<c>&lt;store&gt;/sy11a.arch/&lt;ver&gt;/tools/&lt;tfm&gt;/any</c>) whose store is not the host root bind the store
/// read-only as a whole (GateToolDirectories.LocalStoreFolder, the lint's answer too), right after the tool directory and ahead
/// of its <c>&lt;store&gt;/sy11a.arch</c> folder, so a gate id absent from the store cannot be created there, when the store is
/// a packages root the plan knows (531e050d4: HostPackagesRoot.KnownRoots over the host root and the fixture <c>$HOME</c>; the
/// rows make a store known by linking the fixture home's <c>.nuget/packages</c> to it, ToolPlanFixture.KnowStore, with
/// NUGET_PACKAGES cleared by the fixture); any other local store is refused, naming the known roots. A tool in the host
/// root itself (by its spelling or through a link) gets none: the plan binds that root read-only already. Under the fixture
/// <c>$HOME</c> the store is bound only inside the repository (a writable root); elsewhere in <c>$HOME</c> the read-only
/// <c>$HOME</c> holds it. The gate stores stay the store and the host root. A store that contains <c>$HOME</c> or the repository
/// is refused in each plan's words (the local store's), as are an unknown store and, the follow-up review's m-a, m-b on #1510,
/// a <c>--tool-path</c> layout whose <c>.store/sy11a.arch</c> links out of its names, run by a process that is no gate shim (the
/// test host, as <c>dotnet &lt;dll&gt;</c>): it reads as a local layout whose store the plan does not know. A refused plan
/// creates nothing (no host root). The real-bwrap rows (a gate id cannot be created in the store, the store cannot be renamed) are the
/// <c>local</c> rows of <see cref="ToolPlanToolPathFolderTests"/>' real-bwrap theory, folded there (SYA1201). The fixture root
/// lies in the TMPDIR-based temp root (local-ci: ~/.cache/sy11a-ci/tmp); a root under /tmp or /run, where a store is exempt,
/// skips the rows. Vacuity: the bound shapes (outside, in the repository) and the covering refusals fail on c7ee5b99b, which
/// bound only <c>&lt;store&gt;/sy11a.arch</c> and refused none of these; the unknown and m-a refusals fail on 71fe48d49, which
/// bound such a store whole; the host-root and elsewhere-in-$HOME shapes guard what both already did.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolPlanLocalStoreFolderTests : IDisposable
{
    private const string ContainsHome = "contains $HOME";

    private const string AboveTheRepository = "above the repository";

    private const string Outside = "outside $HOME";

    private const string InTheRepository = "in the repository";

    private const string ElsewhereInTheHome = "elsewhere in $HOME";

    private const string HostRoot = "the host root";

    private const string HostRootLinked = "the host root through a link";

    private const string LinkedOutOfItsNames = "a tool-path layout linked out of its names";

    private const string Unknown = "no packages root the plan knows";

    private readonly ToolPlanFixture _fixture = new("sy11a-local-store-folder-");

    public void Dispose() => _fixture.Dispose();

    // sy11a-arch's tool directory relative to its local store.
    private static string LocalLayout => Path.Combine("sy11a.arch", "1.2.3", "tools", "net10.0", "any");

    // sy11a-arch's tool directory in the local store `relative` (to the fixture root), created, and the store.
    private (string Tool, string Store) LocalStore(string relative)
    {
        string tool = _fixture.Folder(Path.Combine(relative, LocalLayout));
        return (tool, Path.Combine(_fixture.Root, relative));
    }

    // The store folder of sy11a-arch in `store`.
    private static string ArchFolder(string store) => Path.Combine(store, "sy11a.arch");

    // Where the plan binds the store whole and where it does not, by `shape`. A store other than the host root is made known
    // first (the fixture home's `.nuget/packages` links to it, ToolPlanFixture.KnowStore): one outside the fixture $HOME
    // (Outside) and one in the repository under it (InTheRepository, a writable root) are bound right after the tool
    // directory, ahead of their sy11a.arch folder, and pinned; one elsewhere in $HOME (ElsewhereInTheHome) is held by the
    // read-only $HOME; the host root (HostRoot, HostRootLinked: the tool spelled through a link to it) is the plan's own store,
    // bound read-only once already. Neither of the last two gets a bind of its own. In every shape the host root is listed once
    // and no folder of the tail is writable.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, Outside)]
    [InlineData(ToolPlanFixture.Load, Outside)]
    [InlineData(ToolPlanFixture.Restore, InTheRepository)]
    [InlineData(ToolPlanFixture.Load, InTheRepository)]
    [InlineData(ToolPlanFixture.Restore, ElsewhereInTheHome)]
    [InlineData(ToolPlanFixture.Load, ElsewhereInTheHome)]
    [InlineData(ToolPlanFixture.Restore, HostRoot)]
    [InlineData(ToolPlanFixture.Load, HostRoot)]
    [InlineData(ToolPlanFixture.Restore, HostRootLinked)]
    [InlineData(ToolPlanFixture.Load, HostRootLinked)]
    public void ThePlan_BindsTheLocalStoreWhole_OnlyWhereNothingElseHoldsIt(string plan, string shape)
    {
        _fixture.SkipUnlessStoresArePinned();
        string repository = _fixture.Folder(Path.Combine("home", "repo"));
        (string spelled, string[] tail, bool pinned) = Shaped(shape);

        BuildSandbox sandbox = _fixture.Plan(plan, repository: repository, tool: spelled);

        Assert.Equal(tail, sandbox.ReadOnlyPaths.TakeLast(tail.Length), StringComparer.Ordinal);
        Assert.All(tail, folder => Assert.DoesNotContain(folder, sandbox.WritablePaths, StringComparer.Ordinal));
        _ = Assert.Single(sandbox.ReadOnlyPaths, path => string.Equals(path, _fixture.HostRoot, StringComparison.Ordinal));
        Assert.DoesNotContain(Path.Combine(_fixture.Root, "tools"), sandbox.ReadOnlyPaths, StringComparer.Ordinal);
        if (!pinned)
        {
            return;
        }

        Assert.Equal([tail[1], _fixture.HostRoot], sandbox.GateStores, StringComparer.Ordinal);
    }

    // The tool directory the plan of `shape` gets (as spelled), the read-only tail it binds last (the real tool directory, the
    // store when it is bound whole, then the store's sy11a.arch folder), and whether the store is bound and pinned.
    private (string Spelled, string[] Tail, bool Pinned) Shaped(string shape)
    {
        string relative = shape switch
        {
            Outside => Path.Combine("opt", "store"),
            InTheRepository => Path.Combine("home", "repo", ".local-tools"),
            ElsewhereInTheHome => Path.Combine("home", "apps", "store"),
            _ => Path.GetFileName(_fixture.HostRoot),
        };
        (string tool, string store) = LocalStore(relative);
        if (shape is not (HostRoot or HostRootLinked))
        {
            _fixture.KnowStore(store);
        }

        string spelled = shape is HostRootLinked ? Path.Combine(_fixture.Link("linked-host", store), LocalLayout) : tool;
        bool bound = shape is Outside or InTheRepository;
        return (spelled, bound ? [tool, store, ArchFolder(store)] : [tool, ArchFolder(store)], bound);
    }

    // A known store that holds the fixture $HOME (the fixture root) or the repository (`<root>/work` over `<root>/work/repo`),
    // a store that is no packages root the plan knows (Unknown, `<root>/opt/store`), and m-a, m-b (#1510's follow-up review,
    // LinkedOutOfItsNames): refused in the plan's words, and the host root, the one bind the plan creates, is not there.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, ContainsHome)]
    [InlineData(ToolPlanFixture.Load, ContainsHome)]
    [InlineData(ToolPlanFixture.Restore, AboveTheRepository)]
    [InlineData(ToolPlanFixture.Load, AboveTheRepository)]
    [InlineData(ToolPlanFixture.Restore, Unknown)]
    [InlineData(ToolPlanFixture.Load, Unknown)]
    [InlineData(ToolPlanFixture.Restore, LinkedOutOfItsNames)]
    [InlineData(ToolPlanFixture.Load, LinkedOutOfItsNames)]
    public void AStoreThePlanCannotBind_IsRefused_AndThePlanCreatesNothing(string plan, string shape)
    {
        _fixture.SkipUnlessStoresArePinned();
        (string tool, string repository, string expected) = shape switch
        {
            ContainsHome => StoreAboveTheHome(plan),
            AboveTheRepository => StoreAboveTheRepository(plan),
            Unknown => UnknownStore(plan),
            _ => AToolPathLayoutLinkedOutOfItsNames(plan),
        };

        _fixture.AssertRefusedCreatingNothing(plan, repository, tool, expected);
    }

    // The store is the fixture root, which holds the fixture $HOME: refused in the local store's words (#1513).
    private (string Tool, string Repository, string Expected) StoreAboveTheHome(string plan)
    {
        (string tool, string store) = LocalStore(string.Empty);
        _fixture.KnowStore(store);
        string expected = $"the gate's local tool store {store} is or contains $HOME ({RealPath.Of(_fixture.Home)}); {ToolPlanFixture.Subject(plan)} cannot bind it read-only to keep the gate's tool folders in it read-only without covering $HOME (decision 0009, #1513)";
        return (tool, _fixture.Repository, expected);
    }

    // The store is `<root>/work`, which holds the repository `<root>/work/repo`: refused as a gate folder over a writable root.
    private (string Tool, string Repository, string Expected) StoreAboveTheRepository(string plan)
    {
        (string tool, string store) = LocalStore("work");
        _fixture.KnowStore(store);
        string repository = _fixture.Folder(Path.Combine("work", "repo"));
        string expected = $"the gate's local tool store {store} is or contains the writable root {repository}; {ToolPlanFixture.Subject(plan)} cannot keep the gate's tool folders in it read-only without closing that root (decision 0009, #1513)";
        return (tool, repository, expected);
    }

    // The store `<root>/opt/store`, not made known: neither the host root nor the fixture home's `.nuget/packages`.
    private (string Tool, string Repository, string Expected) UnknownStore(string plan)
    {
        (string tool, string store) = LocalStore(Path.Combine("opt", "store"));
        return (tool, _fixture.Repository, _fixture.UnknownStoreRefusal(store, plan));
    }

    // `<root>/tools/.store/sy11a.arch` is a link to `<root>/elsewhere/x`, a folder that does not repeat the id, and the running
    // process is no gate shim: the real tool directory has the local layout, and its store `<root>/elsewhere/x/1.2.3` is no
    // packages root the plan knows. The tool directory is spelled through the link.
    private (string Tool, string Repository, string Expected) AToolPathLayoutLinkedOutOfItsNames(string plan)
    {
        (_, string store) = LocalStore(Path.Combine("elsewhere", "x", "1.2.3"));
        _ = _fixture.Folder(Path.Combine("tools", ".store"));
        string linked = _fixture.Link(Path.Combine("tools", ".store", "sy11a.arch"), Path.Combine(_fixture.Root, "elsewhere", "x"));
        return (Path.Combine(linked, "1.2.3", LocalLayout), _fixture.Repository, _fixture.UnknownStoreRefusal(store, plan));
    }
}
