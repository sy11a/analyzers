using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1369 S1 follow-up: every way the graph read's sandbox can fail is the read's SY-SANDBOX failure - one read, no retry, exit 2,
/// never SY-GRAPH and never an exception that escapes the load. A sandbox that did not start is bwrap's own first line on a
/// nonzero exit (#590, the shared BuildProcess classifier); a sandbox that cannot be built is a read-only path the plan names
/// but the host lacks (BuildSandboxArguments). The fake dotnet runs every host-side call through the real one and answers the
/// graph read itself - inside the real sandbox - with the output and exit its mode file names, counting each read.
/// </summary>
public sealed partial class GraphReadSandboxTests
{
    private const string BwrapLine = "bwrap: Can't mount proc";

    private string FakeDirectory => Path.Combine(Root, "fake-dotnet");

    private string ReadsFile => Path.Combine(FakeDirectory, "reads");

    // A dotnet whose `msbuild` (the graph read) prints `output` and exits with `exitCode`; every other call is the real dotnet.
    // The mode file is sourced, so the answer needs no program from the sandbox's PATH.
    private string FakeGraphReadDotnet(string output, int exitCode)
    {
        string dotnet = FakeDotnets.Install(
            FakeDirectory,
            "if [ \"$1\" = msbuild ]; then\n  echo read >> \"${0%/*}/reads\"\n  . \"${0%/*}/mode\"\nfi\nexec '" + RealPackages.RealDotnet() + "' \"$@\"");
        string quoted = "'" + output.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";
        File.WriteAllText(Path.Combine(FakeDirectory, "mode"), $"printf '%s\\n' {quoted}\nexit {exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture)}\n");
        return dotnet;
    }

    // Exactly one graph read ran and none was retried.
    private void AssertOneRead(string stderr)
    {
        Assert.Equal(1, Reads);
        Assert.DoesNotContain("retrying after", stderr, StringComparison.Ordinal);
    }

    private int Reads => File.Exists(ReadsFile) ? File.ReadAllLines(ReadsFile).Length : 0;

    private BuildRequest FakeReadRequest(string output, int exitCode) =>
        Request(WriteProject("App", Project)) with { DotnetPath = FakeGraphReadDotnet(output, exitCode) };

    [Fact]
    public async Task OnABwrapHost_ASandboxThatDidNotStart_IsOneSandboxReadWithoutARetryAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();

        (AffectedException ex, string stderr) = await LoadAffectedAsync(FakeReadRequest(BwrapLine, exitCode: 1));

        Assert.Equal("SY-SANDBOX", ex.RuleId);
        Assert.False(ex.IsGraphFailure);
        Assert.Contains("the build sandbox did not start: bwrap: ", ex.Message, StringComparison.Ordinal);
        Assert.Contains(BwrapLine, ex.Message, StringComparison.Ordinal);
        AssertOneRead(stderr);
    }

    [Fact]
    public async Task OnABwrapHost_ASandboxThatDidNotStart_IsTheFullModesSandboxReportAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();

        (CheckReport report, string stderr) = await LoadFullAsync(FakeReadRequest(BwrapLine, exitCode: 1));

        Assert.Equal(["SY-SANDBOX"], report.Problems.Select(p => p.Id), StringComparer.Ordinal);
        AssertOneRead(stderr);
    }

    // The controls: bwrap's line that is not the first non-blank line, or a zero exit, is the read's own outcome - the graph
    // failure, retried once.
    [Theory]
    [InlineData("error MSB1009: Project file does not exist.\n" + BwrapLine, 1)]
    [InlineData(BwrapLine, 0)]
    public async Task OnABwrapHost_ABwrapLineThatIsNotTheSandboxsFailure_IsAGraphFailureRetriedOnceAsync(string output, int exitCode)
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();

        (AffectedException ex, string stderr) = await LoadAffectedAsync(FakeReadRequest(output, exitCode));

        Assert.True(ex.IsGraphFailure, ex.RuleId + ": " + ex.Message);
        Assert.Equal(2, Reads);
        Assert.Equal(1, Occurrences(stderr, "retrying after: SY-GRAPH"));
    }

    // A sandbox that cannot be built: the targets directory the plan binds read-only is not on the host, so the sandbox
    // arguments refuse it before bwrap starts.
    private BuildRequest MissingReadOnlyPathRequest(string target) =>
        Request(target, Path.Combine(Root, "no-such-tool", LintTargets));

    private string MissingReadOnlyPath => Path.Combine(Root, "no-such-tool");

    private void AssertTheUnbuiltSandbox(IReadOnlyList<ToolProblem> problems, string stderr)
    {
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SY-SANDBOX", problem.Id);
        Assert.Contains(MissingReadOnlyPath, problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("retrying after", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnABwrapHost_ASandboxThatCannotBeBuilt_IsTheFullModesSandboxReportAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();

        (CheckReport report, string stderr) = await LoadFullAsync(MissingReadOnlyPathRequest(WriteProject("App", Project)));

        AssertTheUnbuiltSandbox(report.Problems, stderr);
    }

    [Fact]
    public async Task OnABwrapHost_ASandboxThatCannotBeBuilt_IsTheAffectedModesSandboxFailureAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();

        (AffectedException ex, string stderr) = await LoadAffectedAsync(MissingReadOnlyPathRequest(WriteProject("App", Project)));

        Assert.False(ex.IsGraphFailure);
        CheckReport report = CheckPipeline.BuildGraphTargetFailureReport("affected", ex, Repository, selfPolicy: false);
        Assert.Equal(2, report.ExitCode);
        AssertTheUnbuiltSandbox(report.Problems, stderr);
    }

    // The closure walk of the affected run's full-build fallback.
    [Fact]
    public async Task OnABwrapHost_ASandboxThatCannotBeBuilt_StopsTheClosureWalkAsSandboxAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();
        (ProjectGraph graph, HashSet<string> expected, string app) = ClosureWalkInput();
        CheckReport? report = null;

        string stderr = await CaptureStderrAsync(async () =>
            report = await CheckPipeline.TryExtendExpectedByReferencesAsync(graph, expected, MissingReadOnlyPathRequest(app), Token));

        CheckReport failure = Assert.IsType<CheckReport>(report);
        Assert.Equal(2, failure.ExitCode);
        AssertTheUnbuiltSandbox(failure.Problems, stderr);
    }

    // Profile mode (check --changed, census): ProfileBuild loads the expected projects through the same
    // CheckPipeline.LoadExpectedProjectsAsync with the profile request, whose inject files the plan binds read-only - here
    // the inject's profile directory is not on the host.
    [Theory]
    [InlineData("changed")]
    [InlineData("census")]
    public async Task OnABwrapHost_ASandboxThatCannotBeBuilt_IsTheProfileLoadsSandboxReportAsync(string mode)
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();
        string injectDirectory = Directory.CreateDirectory(Path.Combine(Root, "inject-run")).FullName;
        string injectFile = WriteFile(Path.Combine(injectDirectory, "sy11a.inject.props"), "<Project />");
        BuildRequest request = Request(WriteProject("App", Project), policy: new PolicyResolution([], [])) with
        {
            InjectFile = injectFile,
            RunInfoTemplate = new CheckRunInfo(mode, BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: null),
        };

        (CheckReport report, string stderr) = await LoadFullAsync(request);

        ToolProblem problem = Assert.Single(report.Problems);
        Assert.Equal("SY-SANDBOX", problem.Id);
        Assert.Contains(Path.Combine(injectDirectory, "profile"), problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("retrying after", stderr, StringComparison.Ordinal);
    }

    // The platform seam: an unsupported platform plans no sandbox and reports no problem (decision 0009: its restore and build
    // run unsandboxed too). It starts nothing, so it holds on every host.
    [Fact]
    public async Task OnAnUnsupportedPlatform_TheGraphReadsPlanIsNoSandboxAndNoProblemAsync()
    {
        using EnvironmentScope scope = new(("HOME", Home));

        (BuildSandbox? sandbox, ToolProblem? problem) = await BuildSandboxStage.PrepareRestorePlanAsync(
            Request(WriteProject("App", Project)), Path.Combine(TempRoot, "reads"), Token, supportedPlatform: false);

        Assert.Null(sandbox);
        Assert.Null(problem);
    }

    [Fact]
    public async Task OnABwrapHost_ASupportedPlatformPlansTheSandboxAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();
        string runDirectory = Directory.CreateDirectory(Path.Combine(TempRoot, "reads")).FullName;

        (BuildSandbox? sandbox, ToolProblem? problem) = await BuildSandboxStage.PrepareRestorePlanAsync(
            Request(WriteProject("App", Project)), runDirectory, Token, supportedPlatform: true);

        Assert.Null(problem);
        AssertContainsPath(runDirectory, Assert.IsType<BuildSandbox>(sandbox).WritablePaths);
    }

    // A hook on the graph read's target that writes into $HOME: the host read can, the sandboxed one cannot (its $HOME is
    // read-only), so the marker tells where the read ran.
    private string HomeMarker => Path.Combine(Home, "graph-read-ran-on-the-host");

    private void PlantHomeMarkerHook()
    {
        File.WriteAllText(Path.Combine(Repository, "Directory.Build.targets"), $"""
            <Project>
              <Target Name="WhereDidTheReadRun" BeforeTargets="Sy11aLintListReferences">
                <WriteLinesToFile File="{HomeMarker}" Lines="host" Overwrite="true" ContinueOnError="true" />
              </Target>
            </Project>
            """);
    }

    // The platform seam on the load itself: on the unsupported platform's answer the load reads on the host, with the same
    // graph a direct host read gives.
    [Fact]
    public async Task OnAnUnsupportedPlatform_TheLoadReadsOnTheHostWithTheSameGraphAsync()
    {
        using EnvironmentScope scope = new(("HOME", Home));
        (string app, BuildRequest request, ProjectGraph direct) = await AppWithLibAndItsHostGraphAsync();
        PlantHomeMarkerHook();

        SandboxedGraphRead read = await SandboxedGraphRead.PrepareAsync(request, Token, supportedPlatform: false);
        ProjectGraph loaded = await read.ReadAsync(app, read.DirectoryFor("graph"), Token);

        AssertTheSameGraph(direct, loaded);
        Assert.True(File.Exists(HomeMarker), "the unsupported platform's read did not run on the host");
    }

    [Fact]
    public async Task OnABwrapHost_ASupportedPlatformsLoadReadsInTheSandboxWithTheSameGraphAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();
        (string app, BuildRequest request, ProjectGraph direct) = await AppWithLibAndItsHostGraphAsync();
        PlantHomeMarkerHook();

        SandboxedGraphRead read = await SandboxedGraphRead.PrepareAsync(request, Token, supportedPlatform: true);
        ProjectGraph loaded = await read.ReadAsync(app, read.DirectoryFor("graph"), Token);

        AssertTheSameGraph(direct, loaded);
        Assert.False(File.Exists(HomeMarker), "the supported platform's read wrote into $HOME, so it ran on the host");
    }

    // A temp root the load cannot write: preparing the load does not throw, the read is the sandbox's failure, and the --full
    // load reports it as SY-SANDBOX, exit 2, unretried.
    private string UnwritableTempRoot()
    {
        string locked = Directory.CreateDirectory(Path.Combine(Root, "locked-temp")).FullName;
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Assert.SkipWhen(CanWrite(locked), "the process writes into a read-only directory (root?), so no temp root is unwritable here");
        return locked;
    }

    private static bool CanWrite(string directory)
    {
        try
        {
            Directory.Delete(Directory.CreateDirectory(Path.Combine(directory, "probe")).FullName);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    [Fact]
    public async Task AnUnwritableTempRoot_PreparesALoadWhoseReadIsTheSandboxsFailureAsync()
    {
        using EnvironmentScope scope = new(("HOME", Home));
        string target = WriteProject("App", Project);
        BuildRequest request = Request(target) with { TempRoot = UnwritableTempRoot() };

        SandboxedGraphRead read = await SandboxedGraphRead.PrepareAsync(request, Token);
        AffectedException ex = await Assert.ThrowsAsync<AffectedException>(async () => await read.ReadAsync(target, read.DirectoryFor("graph"), Token));

        Assert.Equal("SY-SANDBOX", ex.RuleId);
        Assert.Contains("could not be prepared under", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnwritableTempRoot_IsTheFullModesSandboxReportWithoutARetryAsync()
    {
        using EnvironmentScope scope = new(("HOME", Home));
        BuildRequest request = AppRequest(Project) with { TempRoot = UnwritableTempRoot() };

        (CheckReport report, string stderr) = await LoadFullAsync(request);

        ToolProblem problem = Assert.Single(report.Problems);
        Assert.Equal("SY-SANDBOX", problem.Id);
        Assert.Contains("could not be prepared under", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("retrying after", stderr, StringComparison.Ordinal);
    }

    // A dotnet the sandboxed path would refuse to start (not fully qualified) is the load's SY-SANDBOX failure, unretried.
    [Fact]
    public async Task OnABwrapHost_ARelativeDotnetIsTheLoadsSandboxFailureWithoutARetryAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();

        (AffectedException ex, string stderr) = await LoadAffectedAsync(AppRequest(Project) with { DotnetPath = "dotnet" });

        Assert.Equal("SY-SANDBOX", ex.RuleId);
        Assert.DoesNotContain("retrying after", stderr, StringComparison.Ordinal);
    }
}
