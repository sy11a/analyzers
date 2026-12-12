using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.ProcessTests;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1510, #1511 (the review's m2): the lint's restore and build plans (<see cref="BuildSandboxPlan"/>) run from a
/// <c>--tool-path</c> layout outside <c>$HOME</c> bind <c>&lt;path&gt;</c> read-only whole, and in a real bwrap the sandboxed
/// code cannot overwrite the shim <c>&lt;path&gt;/sy11a-lint</c>, create a gate id absent from <c>&lt;path&gt;/.store</c> or
/// rename <c>&lt;path&gt;</c>; the host tree is as it was (the attack the arch plans' row runs, SandboxAttacks). The plans read
/// the tool directory from <see cref="AppContext.BaseDirectory"/>, so the class shares
/// <see cref="BuildSandboxPlanGateToolFoldersTests"/>' serial collection. The run tree is RunTreeFixture's (its root outside
/// /tmp and /run, the fixture <c>$HOME</c> in it); the rows skip where bwrap is missing, untrusted or user namespaces are
/// blocked. Vacuity: both rows pass on the parent of b15554c5f (they guard e88ffdf9f, #1510's first fix) and fail on the
/// commit before e88ffdf9f, which bound only <c>.store/sy11a.lint</c>: the shim is overwritten and <c>.store/sy11a.test</c>
/// created there (the rename of the pinned <c>&lt;path&gt;</c> already failed, since #1506).
/// #1513: the <c>local</c> rows run the lint from a local layout outside <c>$HOME</c> whose store is not the packages root but a
/// root the run knows (the fixture home's <c>.nuget/packages</c> links to it, KnowTheStore; the packages root is
/// <c>&lt;home&gt;/packages</c>): both plans bind the store read-only whole, and in a real bwrap the sandboxed
/// code cannot create a gate id absent from it (<c>&lt;store&gt;/sy11a.test</c>) or rename the store; the host tree is as it was
/// (SandboxAttacks.AssertLocalStoreHeldAsync). The <c>tool-path</c> rows are the #1510 rows above, folded into one theory with
/// them (SYA1201). Vacuity: the <c>local</c> rows fail on the fix's parent (c7ee5b99b), which bound only
/// <c>&lt;store&gt;/sy11a.lint</c>: the store is not listed, and <c>&lt;store&gt;/sy11a.test</c> is created there (the rename of
/// the pinned store already failed, since #1506).
/// </summary>
[Collection(BuildSandboxPlanGateToolFoldersTests.SerialName)]
[UnsupportedOSPlatform("windows")]
public sealed class BuildSandboxPlanToolPathFolderBwrapTests : IDisposable
{
    private const string ToolPath = "tool-path";

    private const string Local = "local";

    private readonly object? _baseDirectory = AppContext.GetData(GateToolFolderPlans.BaseDirectoryKey);

    private readonly RunTreeFixture _tree = new("sy11a-tool-path-bwrap-");

    private readonly string _dotnet = RealPackages.RealDotnet();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        AppContext.SetData(GateToolFolderPlans.BaseDirectoryKey, _baseDirectory);
        _tree.Dispose();
    }

    // #1513: makes the local store `store` a packages root the run knows: the fixture home's ~/.nuget/packages (empty) becomes a
    // link to it, and the run's packages root moves to `<home>/packages` (under the read-only $HOME, not reached); answers that
    // packages root.
    private string KnowTheStore(string store)
    {
        Directory.Delete(_tree.HomePackages);
        _ = Directory.CreateSymbolicLink(_tree.HomePackages, store);
        return Directory.CreateDirectory(Path.Combine(_tree.Home, "packages")).FullName;
    }

    // `layout` is ToolPath (the --tool-path folder `<root>/opt/tools`, #1510) or Local (the local store `<root>/opt/store`,
    // #1513): the folder the plans bind read-only whole, which the attack then tries to change.
    [Theory]
    [InlineData(RunTreeFixture.TheBuild, ToolPath)]
    [InlineData(RunTreeFixture.TheRestore, ToolPath)]
    [InlineData(RunTreeFixture.TheBuild, Local)]
    [InlineData(RunTreeFixture.TheRestore, Local)]
    public async Task InARealBwrap_TheWholeFolderTheGateRunsFrom_CannotBeChangedAsync(string plan, string layout)
    {
        string bubblewrap = await _tree.RequireUsableBubblewrapAsync(Token);
        bool toolPathLayout = layout is ToolPath;
        string folder = Path.Combine(_tree.Root, "opt", toolPathLayout ? "tools" : "store");
        string tool = Directory.CreateDirectory(toolPathLayout ? BuildSandboxPlanToolPathFolderTests.LintUnder(folder) : BuildSandboxPlanLocalStoreFolderTests.LintIn(folder)).FullName;
        GateToolFolderPlans.RunFrom(tool);
        BuildSandbox sandbox = _tree.Plan(plan, _tree.Request(Path.GetDirectoryName(_dotnet) ?? _dotnet, _dotnet, toolPathLayout ? null : KnowTheStore(folder)), bubblewrap);
        Assert.Contains(folder, sandbox.ReadOnlyPaths, StringComparer.Ordinal);

        await (toolPathLayout
            ? SandboxAttacks.AssertToolPathHeldAsync(sandbox, _tree.Repository, folder, tool, Token)
            : SandboxAttacks.AssertLocalStoreHeldAsync(sandbox, _tree.Repository, folder, tool, Token));
    }
}
