using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1510, #1511: sy11a-arch's two tool sandboxes (<see cref="ToolRestoreSandbox"/>, <see cref="ToolLoadSandbox"/>) run from a
/// <c>--tool-path</c> layout (<c>&lt;path&gt;/.store/sy11a.arch/&lt;ver&gt;/sy11a.arch/&lt;ver&gt;/tools/&lt;tfm&gt;/any</c>) bind
/// <c>&lt;path&gt;</c> read-only as a whole (GateToolDirectories.ToolPathFolder, the lint's answer too), right after the tool
/// directory and ahead of its <c>.store/sy11a.arch</c> folder, so the launcher shims there (<c>&lt;path&gt;/sy11a-lint</c>, ...)
/// and the gate ids absent from its <c>.store</c> stay read-only outside the read-only <c>$HOME</c>. Under the fixture
/// <c>$HOME</c> it is bound only inside the repository (a writable root); <c>~/.dotnet/tools</c> is held by the read-only
/// <c>$HOME</c>. The gate stores stay <c>&lt;path&gt;/.store</c> and the host root. A <c>&lt;path&gt;</c> that contains
/// <c>$HOME</c> or the repository is refused in each plan's words, and the refused plan creates nothing (no host root). In
/// the bwrap arguments the <c>--ro-bind</c> of <c>&lt;path&gt;</c> comes after its pin (the store's ancestor binds); in a real
/// bwrap the sandboxed code cannot replace a shim, create a gate id in <c>.store</c> or rename <c>&lt;path&gt;</c>, and the host
/// tree is unchanged. The fixture root lies in the TMPDIR-based temp root (local-ci: ~/.cache/sy11a-ci/tmp); a root under
/// /tmp or /run, where a <c>&lt;path&gt;</c> is exempt, skips the rows, and the real-bwrap row skips on a host without a
/// trusted, working bwrap. Vacuity: every row but the not-listed <c>~/.dotnet/tools</c> one fails on HEAD~1, which bound only
/// <c>.store/sy11a.arch</c> and refused none of these; in its real bwrap the shim is overwritten and <c>.store/sy11a.test</c>
/// created (the rename of the pinned <c>&lt;path&gt;</c> already failed there, since #1508).
/// #1513: the real-bwrap theory also runs sy11a-arch from a local store that is not the host root (its <c>local</c> rows; the
/// plan rows are <see cref="ToolPlanLocalStoreFolderTests"/>): a gate id cannot be created in the store and the store cannot
/// be renamed. Those rows fail on the fix's parent (c7ee5b99b), where <c>&lt;store&gt;/sy11a.test</c> is created.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolPlanToolPathFolderTests : IDisposable
{
    private const string ContainsHome = "contains $HOME";

    private const string AboveTheRepository = "above the repository";

    private const string ToolPath = "tool-path";

    private const string Local = "local";

    private readonly ToolPlanFixture _fixture = new("sy11a-tool-path-folder-");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    // sy11a-arch's tool directory in the --tool-path layout under `relative` (to the fixture root), created, and its `<path>`.
    private (string Tool, string ToolPath) ToolPathLayout(string relative)
    {
        string tool = _fixture.Folder(Path.Combine(relative, ToolPlanGateStoresTests.GlobalLayout));
        return (tool, Path.Combine(_fixture.Root, relative));
    }

    // The store folder of sy11a-arch under `toolPath`.
    private static string ArchStore(string toolPath) => Path.Combine(toolPath, ".store", "sy11a.arch");

    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void ThePlan_BindsTheToolPath_RightAfterTheToolDirectory_AheadOfItsStoreFolder(string plan)
    {
        _fixture.SkipUnlessStoresArePinned();
        (string tool, string toolPath) = ToolPathLayout("opt");

        BuildSandbox sandbox = _fixture.Plan(plan, tool: tool);

        Assert.Equal([tool, toolPath, ArchStore(toolPath)], sandbox.ReadOnlyPaths.TakeLast(3), StringComparer.Ordinal);
        Assert.DoesNotContain(toolPath, sandbox.WritablePaths, StringComparer.Ordinal);
        Assert.Equal([Path.Combine(toolPath, ".store"), _fixture.HostRoot], sandbox.GateStores, StringComparer.Ordinal);
    }

    // Under the fixture $HOME: ~/.dotnet/tools is held by the read-only $HOME bind, so no plan names it; a `<path>` in the
    // repository (a writable root of both plans) is bound.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, ".dotnet/tools", false)]
    [InlineData(ToolPlanFixture.Load, ".dotnet/tools", false)]
    [InlineData(ToolPlanFixture.Restore, "repo/.tools", true)]
    [InlineData(ToolPlanFixture.Load, "repo/.tools", true)]
    public void UnderTheHome_TheToolPathIsBoundOnlyInsideTheRepository(string plan, string relative, bool listed)
    {
        _fixture.SkipUnlessStoresArePinned();
        string repository = _fixture.Folder(Path.Combine("home", "repo"));
        (string tool, string toolPath) = ToolPathLayout(Path.Combine("home", relative));
        string[] tail = listed ? [tool, toolPath, ArchStore(toolPath)] : [tool, ArchStore(toolPath)];

        BuildSandbox sandbox = _fixture.Plan(plan, repository: repository, tool: tool);

        Assert.Equal(tail, sandbox.ReadOnlyPaths.TakeLast(tail.Length), StringComparer.Ordinal);
    }

    // A `<path>` that holds the fixture $HOME (the fixture root) or the repository (`<root>/work` over `<root>/work/repo`):
    // refused in the plan's words, and the host root, the one bind the plan creates, is not there.
    [Theory]
    [InlineData(ToolPlanFixture.Restore, ContainsHome)]
    [InlineData(ToolPlanFixture.Load, ContainsHome)]
    [InlineData(ToolPlanFixture.Restore, AboveTheRepository)]
    [InlineData(ToolPlanFixture.Load, AboveTheRepository)]
    public void AToolPathCoveringTheHomeOrTheRepository_IsRefused_AndThePlanCreatesNothing(string plan, string shape)
    {
        _fixture.SkipUnlessStoresArePinned();
        string subject = ToolPlanFixture.Subject(plan);
        bool aboveHome = shape is ContainsHome;
        (string tool, string toolPath) = ToolPathLayout(aboveHome ? string.Empty : "work");
        string repository = aboveHome ? _fixture.Repository : _fixture.Folder(Path.Combine("work", "repo"));
        string expected = aboveHome
            ? $"the gate's tool-path folder {toolPath} is or contains $HOME ({RealPath.Of(_fixture.Home)}); {subject} cannot bind it read-only to keep the gate's launchers and store read-only without covering $HOME (decision 0009, #1510)"
            : $"the gate's tool folder {toolPath} is or contains the writable root {repository}; {subject} cannot keep the gate's tools read-only without closing that root (decision 0009, #1369 S3)";

        _fixture.AssertRefusedCreatingNothing(plan, repository, tool, expected);
    }

    // The bwrap arguments: `<path>` is pinned on itself (the store's ancestor binds, #1508) and then bound read-only, the
    // read-only bind after the pin.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void ThePlan_BindsTheToolPathReadOnly_AfterItsPin(string plan)
    {
        _fixture.SkipUnlessStoresArePinned();
        (string tool, string toolPath) = ToolPathLayout("opt");
        BuildSandbox sandbox = _fixture.Plan(plan, tool: tool);

        List<string> arguments = [.. BuildSandboxArguments.Build(sandbox, _fixture.Repository, _fixture.Dotnet, ["build"])];

        int pin = ToolLoadSandboxPlanTests.IndexOfBind(arguments, "--dev-bind", toolPath);
        int readOnly = ToolLoadSandboxPlanTests.IndexOfBind(arguments, "--ro-bind", toolPath);
        Assert.InRange(pin, 0, arguments.Count);
        Assert.InRange(readOnly, pin + 3, arguments.Count);
    }

    // In a real bwrap, the ToolPath rows: the sandboxed code cannot overwrite the shim `<path>/sy11a-lint`, create
    // `<path>/.store/sy11a.test/x` (a gate id absent from the store) or rename `<path>`. #1513, the Local rows: sy11a-arch runs
    // from the local store `<root>/opt/store` (not the host root, made known: ToolPlanFixture.KnowStore), and the sandboxed code cannot create `<store>/sy11a.test/x`
    // or rename the store (ToolPlanLocalStoreFolderTests has its plan rows). In both the host tree is as it was (SandboxAttacks,
    // shared with the lint's plans).
    [Theory]
    [InlineData(ToolPlanFixture.Restore, ToolPath)]
    [InlineData(ToolPlanFixture.Load, ToolPath)]
    [InlineData(ToolPlanFixture.Restore, Local)]
    [InlineData(ToolPlanFixture.Load, Local)]
    public async Task InARealBwrap_TheWholeFolderTheToolRunsFrom_CannotBeChangedAsync(string plan, string layout)
    {
        _fixture.SkipUnlessStoresArePinned();
        (string bubblewrap, RestoreNetworkPrograms network) = await _fixture.BubblewrapOrSkipAsync(Token);
        bool toolPathLayout = layout is ToolPath;
        (string tool, string folder) = toolPathLayout
            ? ToolPathLayout("opt")
            : (_fixture.Folder(Path.Combine("opt", "store", "sy11a.arch", "1.2.3", "tools", "net10.0", "any")), Path.Combine(_fixture.Root, "opt", "store"));
        if (!toolPathLayout)
        {
            _fixture.KnowStore(folder);
        }

        BuildSandbox sandbox = _fixture.Plan(plan, bubblewrap: bubblewrap, network: network, tool: tool);

        await (toolPathLayout
            ? SandboxAttacks.AssertToolPathHeldAsync(sandbox, _fixture.Repository, folder, tool, Token)
            : SandboxAttacks.AssertLocalStoreHeldAsync(sandbox, _fixture.Repository, folder, tool, Token));
    }
}
