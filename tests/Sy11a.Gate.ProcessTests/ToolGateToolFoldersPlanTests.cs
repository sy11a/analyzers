using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1369 S3-2: both tool sandboxes of sy11a-arch bind the running tool's own directory and the gate's installed tool folders
/// beside it (<see cref="GateToolDirectories"/>) read-only, so a hostile restore or workspace load cannot plant code the next
/// gate run executes where the store lies outside the read-only <c>$HOME</c>. The fixture store lies under the fixture root,
/// outside the fixture <c>$HOME</c> the plans keep read-only: <c>&lt;root&gt;/store/sy11a.arch/1.2.3/tools/net10.0/any</c> is the
/// tool directory, <c>&lt;root&gt;/store/sy11a.lint/9.9.9/tools/net10.0/any</c> a sibling. The restore refuses a tool directory
/// it cannot keep read-only in its own words (the refusals it now shares with the load, ToolSandboxPlan.ToolDirectory), and
/// both plans refuse a sibling reached through a link or one that holds a writable root. Two rows run a real bwrap and skip on
/// a host without a trusted, working one. Vacuity: every row is new in #1369 S3-2 and fails on the base, the S3-1 head
/// fix/arch-run-packages (844daf240), at compile level first: there <see cref="ToolRestoreSandbox.Plan"/> takes no tool
/// directory (the fixture's <c>Plan</c> and its <c>tool</c> argument do not compile) and <see cref="GateToolDirectories"/> does
/// not exist. Behaviourally the base restore bound neither the tool nor the gate's folders and refused no tool directory, and
/// the base load bound the tool but no gate folder and refused no sibling, so the load rows of the bind, link, run-directory
/// and real-bwrap theories would fail there too; the restore-only rows have no behavioural base, the restore took no tool.
/// #1513: the fixture store is not the host root, so both plans now bind it read-only whole after the tool directory
/// (GateToolDirectories.LocalStoreFolder) where the fixture root is not under /tmp or /run: the bind row's list gained it, and
/// the run-directory row's refusal names the store, which holds the run directory too. Both fail on the fix's parent
/// (c7ee5b99b) there; the rows of the store itself are <see cref="ToolPlanLocalStoreFolderTests"/>. Since the known-root fix
/// (531e050d4) a local store must be a packages root the run knows, so the class makes the fixture store one through the
/// fixture home's <c>.nuget/packages</c> (a link to it; no process-wide NUGET_PACKAGES), and the run-directory refusal of the
/// store speaks in the local store's words.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolGateToolFoldersPlanTests : IDisposable
{
    private const string Verified = "verified tool";

    private readonly ToolPlanFixture _fixture = new("sy11a-tool-gate-folders-");

    // #1513 (531e050d4): the fixture store is made a packages root the plans know (the fixture home's `.nuget/packages` links
    // to it), else both plans refuse a local store that is not the host root.
    public ToolGateToolFoldersPlanTests() => _fixture.KnowStore(Path.Combine(_fixture.Root, "store"));

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Store => Path.Combine(_fixture.Root, "store");

    // The tool directory the plans get: sy11a-arch's in the fixture store.
    private string ArchTool => _fixture.Folder(Path.Combine("store", "sy11a.arch", "1.2.3", "tools", "net10.0", "any"));

    // The sibling the store holds: an installed sy11a-lint.
    private string LintTool => _fixture.Folder(Path.Combine("store", "sy11a.lint", "9.9.9", "tools", "net10.0", "any"));

    private string LintFolder => Path.Combine(Store, "sy11a.lint");

    private string ArchFolder => Path.Combine(Store, "sy11a.arch");

    // #1513: the fixture store is not the host root, so both plans bind it read-only whole (GateToolDirectories.LocalStoreFolder)
    // unless the fixture root lies under /tmp or /run (closed, so exempt).
    private string[] StoreUnlessClosed => _fixture.UnderAClosedTmpfs ? [] : [Store];

    // What each plan binds read-only with the store's tool directory: after the host packages root (and, in the load, the run's
    // packages folder before it), the tool, the store itself (#1513), then the gate's folders in id order.
    private string[] ReadOnlyWithStore(string plan, string tool)
    {
        ToolPackages packages = _fixture.Packages;
        string[] gate = [tool, .. StoreUnlessClosed, LintFolder, ArchFolder];
        return plan is ToolPlanFixture.Restore
            ? [_fixture.Home, _fixture.Sdk, packages.HostRoot, .. gate]
            : [_fixture.Home, _fixture.Sdk, packages.RunFolder, packages.HostRoot, .. gate];
    }

    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void ThePlan_BindsTheToolAndTheGatesToolFoldersReadOnly_AfterTheWritableBinds(string plan)
    {
        string tool = ArchTool;
        _ = LintTool;

        BuildSandbox sandbox = _fixture.Plan(plan, tool: tool);

        Assert.Equal(ReadOnlyWithStore(plan, tool), sandbox.ReadOnlyPaths);
        Assert.DoesNotContain(sandbox.WritablePaths, path => PathHelper.EqualsOrUnder(path, Store, StringComparison.Ordinal));
        List<string> arguments = [.. BuildSandboxArguments.Build(sandbox, _fixture.Repository, _fixture.Dotnet, ["build"])];
        int lastWritable = arguments.LastIndexOf("--bind");
        Assert.All((string[])[tool, LintFolder, ArchFolder], folder => AssertReadOnlyBindAfter(arguments, folder, lastWritable));
    }

    // The restore binds the tool directory by its real path, as the load does.
    [Fact]
    public void TheRestore_BindsTheToolDirectoryByItsRealPath()
    {
        string tool = _fixture.Folder("tool");

        BuildSandbox sandbox = _fixture.Plan(ToolPlanFixture.Restore, tool: _fixture.Link("linked-tool", tool));

        Assert.Equal([_fixture.Home, _fixture.Sdk, _fixture.HostRoot, tool], sandbox.ReadOnlyPaths);
    }

    // The restore refuses a tool directory it cannot keep read-only, in its own words, before anything is created.
    [Theory]
    [InlineData("home")]
    [InlineData("repository")]
    [InlineData("run")]
    [InlineData("file")]
    public void TheRestore_RefusesAToolDirectoryItCannotKeepReadOnly_InItsOwnWords(string shape)
    {
        string file = Path.Combine(_fixture.Root, "tool-file");
        File.WriteAllText(file, "not a folder");
        (string tool, string expected) = shape switch
        {
            "home" => (_fixture.Home, ToolCovering(_fixture.Home, "$HOME")),
            "repository" => (_fixture.Repository, ToolCovering(_fixture.Repository, "the repository")),
            "run" => (_fixture.Run, ToolCovering(_fixture.Run, "the run directory")),
            _ => (file, $"the tool directory {file} is not a directory; the restore sandbox cannot keep the tool read-only (decision 0009, #1369)"),
        };

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => _fixture.Plan(ToolPlanFixture.Restore, tool: tool));

        Assert.Equal(expected, refusal.Message);
        AssertNothingCreated();
    }

    // A sibling reached through a link: either plan refuses it in its own words, before anything is created.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void ASiblingReachedThroughALink_IsRefusedInThePlansWords(string plan)
    {
        string tool = ArchTool;
        string elsewhere = _fixture.Folder("elsewhere");
        _ = _fixture.Link(Path.Combine("store", "sy11a.lint"), elsewhere);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => _fixture.Plan(plan, tool: tool));

        Assert.Equal(
            $"the gate's tool folder {LintFolder} is reached through a link ({elsewhere}); {ToolPlanFixture.Subject(plan)} binds it read-only by its spelling, which the link could carry elsewhere, so it cannot keep the gate's tools read-only (decision 0009, #1369 S3)",
            refusal.Message);
        AssertNothingCreated();
    }

    // A sibling that holds the run directory: its read-only bind would close it, so either plan refuses it. #1513: the store
    // above it, bound whole now (it is not the host root), holds the run directory too and is judged first, so the refusal
    // names the store, in the local store's words; under /tmp or /run (the store exempt) it still names the sibling.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public void ASiblingHoldingTheRunDirectory_IsRefusedInThePlansWords(string plan)
    {
        string tool = ArchTool;
        string run = _fixture.Folder(Path.Combine("store", "sy11a.lint", "run"));
        string subject = ToolPlanFixture.Subject(plan);
        string expected = _fixture.UnderAClosedTmpfs
            ? $"the gate's tool folder {LintFolder} is or contains the writable root {run}; {subject} cannot keep the gate's tools read-only without closing that root (decision 0009, #1369 S3)"
            : $"the gate's local tool store {Store} is or contains the writable root {run}; {subject} cannot keep the gate's tool folders in it read-only without closing that root (decision 0009, #1513)";

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => _fixture.Plan(plan, run: run, tool: tool));

        Assert.Equal(expected, refusal.Message);
        Assert.False(Directory.Exists(_fixture.HostRoot), "a refused plan created the host packages root");
    }

    // In a real bwrap: a write into the installed sibling's dll and into the tool's own dll fails read-only (EROFS) and both stay
    // as they were; the repository stays writable. On the base (844daf240) the restore bound neither and the load only the tool.
    [Theory]
    [InlineData(ToolPlanFixture.Restore)]
    [InlineData(ToolPlanFixture.Load)]
    public async Task InARealBwrap_TheGatesToolFoldersRefuseWritesAsync(string plan)
    {
        (string bubblewrap, RestoreNetworkPrograms network) = await _fixture.BubblewrapOrSkipAsync(Token);
        string tool = ArchTool;
        string lint = Path.Combine(LintTool, "Sy11a.Lint.dll");
        string arch = Path.Combine(tool, "Sy11a.Arch.dll");
        await File.WriteAllTextAsync(lint, Verified, Token);
        await File.WriteAllTextAsync(arch, Verified, Token);
        BuildSandbox sandbox = _fixture.Plan(plan, bubblewrap: bubblewrap, network: network, tool: tool);

        await ToolPlanFixture.AssertWritesRefusedAsync(sandbox, _fixture.Repository, [lint, arch], Token);
    }

    // `path` first appears in the bwrap arguments as `--ro-bind path path`, after the argument index `after`.
    private static void AssertReadOnlyBindAfter(List<string> arguments, string path, int after)
    {
        int at = arguments.IndexOf(path);
        Assert.InRange(at, Math.Max(1, after + 1), arguments.Count - 2);
        Assert.Equal(["--ro-bind", path, path], arguments.GetRange(at - 1, 3));
    }

    // A read-only tool directory over $HOME or a writable root would close it (the read-only binds mount last).
    private static string ToolCovering(string tool, string what)
        => $"the tool directory {tool} is or contains {what} ({tool}); the restore sandbox cannot bind it read-only without closing {what} (decision 0009, #1369)";

    // A refused plan creates no host packages root (#1369 S3-1: a plan creates a missing one) and leaves the run directory empty.
    private void AssertNothingCreated()
    {
        Assert.False(Directory.Exists(_fixture.HostRoot), "a refused plan created the host packages root");
        Assert.Empty(Directory.EnumerateFileSystemEntries(_fixture.Run));
    }
}
