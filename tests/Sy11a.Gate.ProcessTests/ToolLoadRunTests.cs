using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1369 S4-2a: <see cref="ToolLoadRun"/>, the start of a tool's load child moved into the gate from sy11a-arch's
/// LoadChildProcess so that sy11a-arch and sy11a-test start it through one code path. On Linux a request without a bwrap is
/// refused with the request's own no-bwrap text and one without the run's packages with its own no-packages text, as the
/// result's <see cref="ToolLoadResult.SandboxRefusal"/>: the stand-in dotnet is never started, and nothing is created in the
/// run directory, the run's packages folder or <c>$HOME</c>, and no host packages root. The rows use
/// <see cref="ToolPlanFixture"/>, which points <c>HOME</c> at a fixture and clears <c>XDG_CACHE_HOME</c> and
/// <c>NUGET_PACKAGES</c>; all three are process wide and put back. Linux only (decision 0009).
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolLoadRunTests : IDisposable
{
    private const string NoBubblewrap = "sy11a-gate-tests: the load has no bwrap of its decision";

    private const string NoPackages = "sy11a-gate-tests: the sandboxed load has no packages folder of its run";

    private const string Subject = "the gate tests' load sandbox";

    private const string BwrapLine = "bwrap: Creating new namespace failed: Operation not permitted";

    private readonly ToolPlanFixture _fixture = new("sy11a-tool-load-run-");

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The request of the rows over the fixture: the stand-in `dotnet`, the fixture's repository and tool directory, the gate
    // tests' texts, and the given bwrap and packages.
    private ToolLoadRequest RequestOf(string dotnet, string? bubblewrap, ToolPackages? packages, string? tool = null)
    {
        return new ToolLoadRequest(
            dotnet,
            _fixture.Repository,
            _fixture.Repository,
            tool ?? _fixture.Tool,
            Workspace: null,
            "sy11a-gate-tests: the load runs unsandboxed",
            NoBubblewrap,
            NoPackages,
            Subject,
            BubblewrapPath: bubblewrap,
            Packages: packages);
    }

    // The load under `bubblewrap` and `packages` with `extraEnvironment`, of a stand-in dotnet that marks its start, which the
    // load refuses (no process result): the refusal, and whether the stand-in dotnet ran.
    private async Task<(string? Refusal, bool DotnetRan)> RefusedLoadAsync(string? bubblewrap, ToolPackages? packages, IReadOnlyList<KeyValuePair<string, string>> extraEnvironment)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the tool sandboxes are Linux only (decision 0009)");
        (string dotnet, string marker) = await HostileRepository.MarkerScriptAsync(_fixture.Sdk, "dotnet", Token, exitCode: 0);
        ToolLoadResult result = await ToolLoadRun.RunAsync(RequestOf(dotnet, bubblewrap, packages), _ => ["msbuild", "-nologo"], _fixture.Run, extraEnvironment, Token);
        Assert.Null(result.Process);
        return (result.SandboxRefusal, File.Exists(marker));
    }

    // A stand-in bwrap at a full path that prints bwrap's own failure line (BwrapLine) and exits 1: a sandbox that did not
    // start, after the plan was made.
    private async Task<string> NotStartingBubblewrapAsync()
    {
        string bubblewrap = Path.Combine(_fixture.Folder("bwrap-bin"), "bwrap");
        await File.WriteAllTextAsync(bubblewrap, "#!/bin/sh\nprintf '%s\\n' '" + BwrapLine + "' >&2\nexit 1\n", Token);
        File.SetUnixFileMode(bubblewrap, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return bubblewrap;
    }

    // The refused load started no dotnet and created nothing in the run directory, the run's packages folder, $HOME or the host
    // packages root (the plan creates a missing one).
    private void AssertNothingStartedOrCreated(bool dotnetRan)
    {
        Assert.False(dotnetRan, "the refused load started the dotnet");
        Assert.Empty(Directory.EnumerateFileSystemEntries(_fixture.Run));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_fixture.RunFolder));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_fixture.Home));
        Assert.False(Path.Exists(_fixture.HostRoot), "the refused load created the host packages root");
    }

    // #1369 S4-2a: a Linux request with a null bwrap is the request's NoBubblewrapRefusal (never a child on the host), and one
    // with a bwrap but null packages its NoPackagesRefusal; neither starts the stand-in dotnet or creates anything. Vacuity: the
    // row does not compile on c17649e6c (ToolLoadRun, ToolLoadRequest and ToolLoadResult are missing).
    [Theory]
    [InlineData("bubblewrap")]
    [InlineData("packages")]
    public async Task RunAsync_WithoutABubblewrapOrThePackages_IsTheRequestsRefusal_AndNothingIsStartedOrCreatedAsync(string missing)
    {
        (string? refusal, bool dotnetRan) = await RefusedLoadAsync(
            missing is "bubblewrap" ? null : ToolPlanFixture.AnyBubblewrap,
            missing is "packages" ? null : _fixture.Packages,
            []);

        Assert.Equal(missing is "bubblewrap" ? NoBubblewrap : NoPackages, refusal, StringComparer.Ordinal);
        AssertNothingStartedOrCreated(dotnetRan);
    }

    // #1369 S4-2b (the S4-2a review minor): an extra environment entry named NUGET_PACKAGES or NUGET_FALLBACK_PACKAGES (ordinal)
    // would point the child at another packages folder than the run's; the load sets the pair itself, so the entry is the
    // result's SandboxRefusal before anything is planned or started, with a bwrap and the packages given. Vacuity: on 9033bcc4f
    // the entry was appended after the pair and the load was planned and started.
    [Theory]
    [InlineData("NUGET_PACKAGES")]
    [InlineData("NUGET_FALLBACK_PACKAGES")]
    public async Task RunAsync_AnExtraEnvironmentEntryThatSetsTheNuGetPair_IsRefusedBeforeAnythingIsPlannedAsync(string variable)
    {
        (string? refusal, bool dotnetRan) = await RefusedLoadAsync(
            ToolPlanFixture.AnyBubblewrap, _fixture.Packages, [new("MSBUILDLOGTASKINPUTS", "1"), new(variable, Path.Combine(_fixture.Root, "elsewhere"))]);

        Assert.Equal($"the load's extra environment sets {variable}, which the load sets itself to the run's packages (decision 0009, #1369)", refusal, StringComparer.Ordinal);
        AssertNothingStartedOrCreated(dotnetRan);
    }

    // #1369 S4-2b: a bwrap that did not start (its own `bwrap: ` first line and a non-zero exit; here a stand-in bwrap at a full
    // path that prints the line and exits 1) is the result's SandboxRefusal, BuildProcess.ThrowIfSandboxDidNotStart's text,
    // never a load that ran and failed: no process result, and the stand-in dotnet never ran. Vacuity: on 9033bcc4f the
    // branch is the same (S4-2a); the row pins it for sy11a-test's graph read and build, which take this path since S4-2b.
    [Fact]
    public async Task RunAsync_ABubblewrapThatDidNotStart_IsTheSandboxRefusal_AndTheDotnetNeverRanAsync()
    {
        string bubblewrap = await NotStartingBubblewrapAsync();

        (string? refusal, bool dotnetRan) = await RefusedLoadAsync(bubblewrap, _fixture.Packages, []);

        Assert.Equal("the build sandbox did not start: " + BwrapLine, refusal, StringComparer.Ordinal);
        Assert.False(dotnetRan, "the dotnet ran although bwrap did not start");
    }

    // #1369 S4-2b review minor 2: the overload with `argumentsFor` hands it the tool directory the start binds
    // (ToolLoadStart.ToolDirectory), once the plan is made: for a request whose tool directory is spelled through a link, the
    // real path the plan binds read-only, not the request's spelling, and exactly once. The stand-in bwrap does not start, so
    // nothing runs. Vacuity: on 856b93a5e RunAsync has no `argumentsFor` overload (the row does not compile).
    [Fact]
    public async Task RunAsync_HandsArgumentsForTheBoundToolDirectory_TheRealPathNotTheLinkedSpellingAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the tool sandboxes are Linux only (decision 0009)");
        string bubblewrap = await NotStartingBubblewrapAsync();
        (string dotnet, _) = await HostileRepository.MarkerScriptAsync(_fixture.Sdk, "dotnet", Token, exitCode: 0);
        string linkedTool = _fixture.Link("tool-link", _fixture.Tool);
        List<string> handed = [];

        ToolLoadResult result = await ToolLoadRun.RunAsync(
            RequestOf(dotnet, bubblewrap, _fixture.Packages, linkedTool),
            toolDirectory =>
            {
                handed.Add(toolDirectory);
                return ["msbuild", "-nologo"];
            },
            _fixture.Run,
            [],
            Token);

        Assert.Equal([_fixture.Tool], handed, StringComparer.Ordinal);
        Assert.NotEqual(linkedTool, _fixture.Tool, StringComparer.Ordinal);
        Assert.Equal("the build sandbox did not start: " + BwrapLine, result.SandboxRefusal, StringComparer.Ordinal);
    }
}
