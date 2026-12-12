using System.Runtime.Versioning;
using Sy11a.Gate.Tests;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1456: sy11a-arch's two tool sandboxes (<see cref="ToolRestoreSandbox"/>, <see cref="ToolLoadSandbox"/>) carry the fixture
/// <c>$HOME</c>, so their argument lists hold the same block the lint's plans do: every real folder above <c>$HOME</c> other
/// than <c>/</c> mounted on itself, top-down, right after the <c>--dev-bind / /</c> seed, then the <c>/dev/shm</c> and
/// <c>/dev/mqueue</c> mounts (#1474, where the host has those folders), then <c>--proc</c>. #1473: both plans set
/// <c>DOTNET_EnableDiagnostics=0</c>. #1508: the fixture's tool directory is a bin/ one, so the plans' one gate store is the
/// host packages root, outside the fixture <c>$HOME</c>: it is mounted on itself between the block and the device mounts
/// (<see cref="BuildSandbox.GateStores"/>, stage A), unless the fixture root lies under /tmp or /run, where the plans pin
/// nothing. The store expectation fails on the commit before #1508 outside /tmp and /run (the tool plans named no gate store);
/// under them the row is the #1456 row unchanged. The store rows of their own are <c>ToolPlanGateStoresTests</c>.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolPlanHomeAncestorBindsTests : IDisposable
{
    private readonly ToolPlanFixture _fixture = new("sy11a-tool-home-ancestors-");

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void TheToolPlan_MountsEveryFolderAboveTheHomeOnItselfRightAfterTheSeed(string plan)
    {
        string home = RealPath.Of(_fixture.Home);

        BuildSandbox sandbox = _fixture.Plan(plan);
        List<string> arguments = [.. BuildSandboxArguments.Build(sandbox, _fixture.Repository, _fixture.Dotnet, ["build"])];

        Assert.Equal(home, sandbox.RestoreHome?.Home);
        int afterAncestors = ToolPlanFixture.AfterTheHomeAncestors(arguments, home);
        string[] stores = _fixture.UnderAClosedTmpfs ? [] : StoreBinds(_fixture.HostRoot, home);
        string[] device = SandboxArgumentExpectations.DeviceIpc();
        Assert.Equal([.. stores, .. device, "--proc"], arguments.GetRange(afterAncestors, stores.Length + device.Length + 1), StringComparer.Ordinal);
    }

    // Stage A of the gate store `store` outside `home`: the store and each folder above it other than /, top-down, without the
    // home and the folders above it, which the home's block mounts already.
    private static string[] StoreBinds(string store, string home)
    {
        HashSet<string> mounted = new(ToolPlanFixture.SelfAndAncestors(home), StringComparer.Ordinal);
        return ToolPlanFixture.IdentityDevBinds(ToolPlanFixture.SelfAndAncestors(store).Where(folder => folder is not "/" && !mounted.Contains(folder)).Reverse());
    }

    // #1473: the .NET processes in either tool sandbox open no diagnostics socket and no debugger FIFOs: the plan sets
    // DOTNET_EnableDiagnostics=0, once, in the environment block before --chdir.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void TheToolPlan_SetsDotnetEnableDiagnosticsToZero(string plan)
        => SandboxArgumentExpectations.AssertDiagnosticsOff(BuildSandboxArguments.Build(_fixture.Plan(plan), _fixture.Repository, _fixture.Dotnet, ["build"]));
}
