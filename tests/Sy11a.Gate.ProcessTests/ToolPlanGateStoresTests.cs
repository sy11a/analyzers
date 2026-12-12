using System.Runtime.Versioning;
using Sy11a.Gate.Tests;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1508 (the #1506 follow-up review): sy11a-arch's two tool sandboxes (<see cref="ToolRestoreSandbox"/>,
/// <see cref="ToolLoadSandbox"/>) bind the gate's tool folders of the tool directory's store and the host packages root
/// read-only, and since #1508 name those stores in <see cref="BuildSandbox.GateStores"/>, as the lint's plans do since #1506:
/// a rename of an ancestor of a read-only mount is allowed, so code that can write above a store could move it away and plant
/// another at its spelling for the next gate run. The stores, by their real paths and in this order: the tool directory's own
/// (a <c>--tool-path</c> layout <c>&lt;path&gt;/.store/sy11a.arch/&lt;ver&gt;/sy11a.arch/&lt;ver&gt;/tools/&lt;tfm&gt;/any</c>, or
/// a local-tool layout <c>&lt;store&gt;/sy11a.arch/&lt;ver&gt;/tools/&lt;tfm&gt;/any</c>; none from a bin/ directory), then the
/// host packages root; a store that is the host root is named once. A store in the run directory, the run's packages folder
/// or under /tmp (a tmpfs every sandbox closes) is left out, both left out is null, and the run's packages folder is never
/// named. One row per plan reads the stores' stage A mounts off the bwrap arguments, and one per plan runs a real bwrap in
/// which the pinned tool store and its parent cannot be moved away. The fixture root lies in the TMPDIR-based temp root
/// (local-ci: ~/.cache/sy11a-ci/tmp); a root under /tmp or /run, where every fixture store is exempt, skips the rows, and the
/// real-bwrap rows skip on a host without a trusted, working bwrap. Vacuity: every row but the null one fails on the commit
/// before #1508, where the tool plans set no GateStores (null; behaviourally both moves succeed there, as in the control rows
/// of <see cref="BuildSandboxGateStoreBwrapTests"/>); the null row passes there and guards the exemption. #1513 (531e050d4):
/// a local store other than the host root must be a packages root the plans know, so the local rows make theirs known through
/// the fixture home's <c>.nuget/packages</c> (KnownLocalTool).
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolPlanGateStoresTests : IDisposable
{
    private const string Version = "1.2.3";

    private const string Global = "global";

    private const string Local = "local";

    private const string Linked = "linked";

    private const string Bin = "bin";

    private const string HostRootStore = "host root";

    private const string ToolInRun = "tool store in the run directory";

    private const string ToolIsRunFolder = "tool store is the run's packages folder";

    private const string ToolUnderTmp = "tool store under /tmp";

    private const string HostRootUnderTmp = "host root under /tmp";

    private const string BothExempt = "both exempt";

    private readonly ToolPlanFixture _fixture = new("sy11a-tool-gate-stores-");

    // A folder of this row under /tmp, created on first use, removed on dispose.
    private string? _underTmp;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // sy11a-arch's tool directory relative to its `--tool-path` store's parent.
    internal static string GlobalLayout => Path.Combine(".store", "sy11a.arch", Version, "sy11a.arch", Version, "tools", "net10.0", "any");

    // A folder of the row under /tmp, which every sandbox closes with a tmpfs; named after the fixture root, so it is unique.
    private string UnderTmp => _underTmp ??= Directory.CreateDirectory(Path.Combine("/tmp", Path.GetFileName(_fixture.Root))).FullName;

    // The host packages root under /tmp (missing: the plans create it), with the fixture's run folder.
    private ToolPackages TmpPackages => _fixture.Packages with { HostRoot = Path.Combine(UnderTmp, "host-packages") };

    public void Dispose()
    {
        _fixture.Dispose();
        if (_underTmp is null)
        {
            return;
        }

        Directory.Delete(_underTmp, recursive: true);
    }

    // `parts` under the fixture root.
    private string Under(params string[] parts) => Path.Combine([_fixture.Root, .. parts]);

    // sy11a-arch's tool directory in the `--tool-path` store `<parent>/.store` (`parent` relative to the fixture root), created.
    private string GlobalTool(string parent) => _fixture.Folder(Path.Combine(parent, GlobalLayout));

    // sy11a-arch's tool directory in the local-tool store `store` (relative to the fixture root), created.
    private string LocalTool(string store) => _fixture.Folder(Path.Combine(store, "sy11a.arch", Version, "tools", "net10.0", "any"));

    // #1513 (531e050d4): sy11a-arch's tool directory in the local-tool store `store`, created, with the store made a packages
    // root the plans know (ToolPlanFixture.KnowStore): an unknown local store other than the host root is refused.
    private string KnownLocalTool(string store)
    {
        string tool = LocalTool(store);
        _fixture.KnowStore(Under(store));
        return tool;
    }

    // The tool directory of a layout and the stores the plans pin with the fixture's host root. The linked layout reaches the
    // `--tool-path` store through a link to its parent: the store is named by its real path.
    private (string Tool, string[] Stores) Layout(string layout)
    {
        return layout switch
        {
            Global => (GlobalTool("opt"), [Under("opt", ".store"), _fixture.HostRoot]),
            Local => (KnownLocalTool("store"), [Under("store"), _fixture.HostRoot]),
            Linked => (LinkedGlobalTool(), [Under("opt", ".store"), _fixture.HostRoot]),
            Bin => (_fixture.Tool, [_fixture.HostRoot]),
            _ => (LocalTool("host-packages"), [_fixture.HostRoot]),
        };
    }

    // The `--tool-path` tool under <root>/opt, spelled through the link <root>/linked -> <root>/opt.
    private string LinkedGlobalTool()
    {
        _ = GlobalTool("opt");
        return Path.Combine(_fixture.Link("linked", Under("opt")), GlobalLayout);
    }

    // The tool directory, the packages and the stores the plans pin of an exempt shape (null: none).
    private (string Tool, ToolPackages Packages, string[]? Stores) Exempt(string shape)
    {
        return shape switch
        {
            ToolInRun => (GlobalTool("run"), _fixture.Packages, [_fixture.HostRoot]),
            ToolIsRunFolder => (KnownLocalTool("run-packages"), _fixture.Packages, [_fixture.HostRoot]),
            ToolUnderTmp => (Directory.CreateDirectory(Path.Combine(UnderTmp, GlobalLayout)).FullName, _fixture.Packages, [_fixture.HostRoot]),
            HostRootUnderTmp => (GlobalTool("opt"), TmpPackages, [Under("opt", ".store")]),
            _ => (GlobalTool("run"), TmpPackages, null),
        };
    }

    [Theory]
    [InlineData(ToolPlanFixture.Restore, Global)]
    [InlineData(ToolPlanFixture.Load, Global)]
    [InlineData(ToolPlanFixture.Restore, Local)]
    [InlineData(ToolPlanFixture.Load, Local)]
    [InlineData(ToolPlanFixture.Restore, Linked)]
    [InlineData(ToolPlanFixture.Load, Linked)]
    [InlineData(ToolPlanFixture.Restore, Bin)]
    [InlineData(ToolPlanFixture.Load, Bin)]
    [InlineData(ToolPlanFixture.Restore, HostRootStore)]
    [InlineData(ToolPlanFixture.Load, HostRootStore)]
    public void ThePlan_PinsTheToolsStoreAndTheHostRoot_ByTheirRealPathsInThatOrder(string plan, string layout)
    {
        _fixture.SkipUnlessStoresArePinned();
        (string tool, string[] stores) = Layout(layout);

        BuildSandbox sandbox = _fixture.Plan(plan, tool: tool);

        Assert.Equal(stores, sandbox.GateStores);
    }

    // A store the sandboxed code cannot reach on the host's tree, or the run's own throwaway, is left out; the run's packages
    // folder is never named.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, ToolInRun)]
    [InlineData(ToolPlanFixture.Load, ToolInRun)]
    [InlineData(ToolPlanFixture.Restore, ToolIsRunFolder)]
    [InlineData(ToolPlanFixture.Load, ToolIsRunFolder)]
    [InlineData(ToolPlanFixture.Restore, ToolUnderTmp)]
    [InlineData(ToolPlanFixture.Load, ToolUnderTmp)]
    [InlineData(ToolPlanFixture.Restore, HostRootUnderTmp)]
    [InlineData(ToolPlanFixture.Load, HostRootUnderTmp)]
    [InlineData(ToolPlanFixture.Restore, BothExempt)]
    [InlineData(ToolPlanFixture.Load, BothExempt)]
    public void ThePlan_LeavesOutAStoreInTheRunsFoldersOrUnderTmp(string plan, string shape)
    {
        _fixture.SkipUnlessStoresArePinned();
        (string tool, ToolPackages packages, string[]? stores) = Exempt(shape);

        BuildSandbox sandbox = _fixture.Plan(plan, packages: packages, tool: tool);

        Assert.Equal(stores, sandbox.GateStores);
        Assert.DoesNotContain(_fixture.RunFolder, sandbox.GateStores ?? [], StringComparer.Ordinal);
    }

    // The plan's stores reach the bwrap arguments: the `--tool-path` store's parent, the store and the host root, each mounted
    // on itself, top-down, right after the folders above $HOME (whose block holds the fixture root and the folders above it)
    // and before the device mounts and --proc.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void ThePlan_MountsTheToolsStoreAndTheHostRootOnThemselves_RightAfterTheHomesAncestors(string plan)
    {
        _fixture.SkipUnlessStoresArePinned();
        BuildSandbox sandbox = _fixture.Plan(plan, tool: GlobalTool("opt"));

        List<string> arguments = [.. BuildSandboxArguments.Build(sandbox, _fixture.Repository, _fixture.Dotnet, ["build"])];

        int afterAncestors = ToolPlanFixture.AfterTheHomeAncestors(arguments, RealPath.Of(_fixture.Home));
        string[] expected = [.. ToolPlanFixture.IdentityDevBinds([Under("opt"), Under("opt", ".store"), _fixture.HostRoot]), .. SandboxArgumentExpectations.DeviceIpc(), "--proc"];
        Assert.Equal(expected, arguments.GetRange(afterAncestors, expected.Length), StringComparer.Ordinal);
    }

    // In a real bwrap: the sandboxed code cannot move the `--tool-path` store or its parent away on the host. Since #1510 the
    // parent (the `--tool-path` folder) is bound read-only whole, so the store's move fails with EROFS before its pin is
    // looked at; the parent, pinned, fails with EBUSY. On the commit before #1508 both moves succeed.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public async Task InARealBwrap_ThePinnedToolStoreAndItsParent_CannotBeMovedAwayAsync(string plan)
    {
        _fixture.SkipUnlessStoresArePinned();
        (string bubblewrap, RestoreNetworkPrograms network) = await _fixture.BubblewrapOrSkipAsync(Token);
        string tool = GlobalTool("opt");
        string store = Under("opt", ".store");
        string parent = Under("opt");
        BuildSandbox sandbox = _fixture.Plan(plan, bubblewrap: bubblewrap, network: network, tool: tool);

        string[] lines = await SandboxAttacks.RunInBwrapAsync(sandbox, _fixture.Repository, BuildSandboxGateStoreBwrapTests.MoveScript, [store, store + ".old", parent, parent + ".x"], Token);

        BuildSandboxGateStoreBwrapTests.AssertBothMovesRefused(lines, store, parent, SandboxAttacks.ReadOnly);
        Assert.True(Directory.Exists(tool), "the tool directory left its spelling on the host");
    }
}
