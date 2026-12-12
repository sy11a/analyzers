using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1369: the lint's project-graph read (<c>dotnet msbuild -t:Sy11aLintListReferences</c>) executes repository targets, so it
/// runs inside the restore's sandbox (SandboxedGraphRead over BuildSandboxStage.PrepareRestorePlanAsync), never on the host; a
/// sandbox Linux cannot provide fails the read closed as SY-SANDBOX, without the retry an ordinary read failure gets. Right
/// before the build the gate's own files are hash-checked (GateFilesCheck): a targets name the manifest does not know, or a
/// targets file with other bytes, stops the run with no build. The rows point HOME at a fixture home and some set PATH, both
/// process-wide, and capture the process's stderr, so the class runs alone. Rows that need the real sandbox skip on a host
/// without a usable bwrap.
/// </summary>
[Collection(RestoreHomeBindsTests.SerialName)]
[UnsupportedOSPlatform("windows")]
public sealed partial class GraphReadSandboxTests : IDisposable
{
    private const string LintTargets = GraphReadFixture.LintTargets;

    // A project file MSBuild cannot load.
    private const string BrokenProject = "<Project><Broken";

    private const string Project = GraphReadFixture.Project;

    private const string ProjectWithLib = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net11.0</TargetFramework>
          </PropertyGroup>
          <ItemGroup>
            <ProjectReference Include="../Lib/Lib.csproj" />
          </ItemGroup>
        </Project>
        """;

    // Counts every build that reaches the compiler, so a row can say no build ran.
    private const string CountBuildTargets = """
        <Project>
          <Target Name="CountBuild" BeforeTargets="CoreCompile">
            <WriteLinesToFile File="$(MSBuildProjectDirectory)/builds.txt" Lines="build" Overwrite="false" />
          </Target>
        </Project>
        """;

    // The directories, the request and the sandbox decisions the rows share with GraphReadSandboxNetworkTests.
    private readonly GraphReadFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Root => _fixture.Root;

    private string Home => _fixture.Home;

    private string Repository => _fixture.Repository;

    private string Packages => _fixture.Packages;

    private string TempRoot => _fixture.TempRoot;

    private string ToolCopy => _fixture.ToolCopy;

    public void Dispose() => _fixture.Dispose();

    private static void RequireLinux() => GraphReadFixture.RequireLinux();

    private string PathWithoutBwrap() => _fixture.PathWithoutBwrap();

    private string WriteProject(string name, string content) => _fixture.WriteProject(name, content);

    private string CopyLintTargets(string name = LintTargets) => _fixture.CopyLintTargets(name);

    private BuildRequest Request(string target, string? targetsPath = null, PolicyResolution? policy = null)
        => _fixture.Request(target, targetsPath, policy);

    private static string Trim(string path) => Path.TrimEndingDirectorySeparator(path);

    private static void AssertContainsPath(string expected, IReadOnlyList<string> paths) =>
        Assert.Contains(Trim(expected), paths.Select(p => Trim(p)), StringComparer.Ordinal);

    // Runs `body` with the process stderr captured, and hands back what it wrote.
    private static async Task<string> CaptureStderrAsync(Func<Task> body)
    {
        await using StringWriter error = new();
        TextWriter original = Console.Error;
        Console.SetError(error);
        try
        {
            await body();
        }
        finally
        {
            Console.SetError(original);
        }

        return error.ToString();
    }

    private static int Occurrences(string text, string what) => Regex.Count(text, Regex.Escape(what));

    [Fact]
    public async Task OnABwrapHost_TheGraphReadsPlanIsTheRestoresWithTheRunDirectoryWritableAndTheToolAndTargetsReadOnlyAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();

        (string runDirectory, _, BuildSandbox plan) = await _fixture.AppRestorePlanAsync();

        AssertContainsPath(runDirectory, plan.WritablePaths);
        AssertContainsPath(AppContext.BaseDirectory, plan.ReadOnlyPaths);
        AssertContainsPath(ToolCopy, plan.ReadOnlyPaths);
        Assert.DoesNotContain(Trim(AppContext.BaseDirectory), plan.WritablePaths.Select(p => Trim(p)), StringComparer.Ordinal);
        Assert.DoesNotContain(Trim(ToolCopy), plan.WritablePaths.Select(p => Trim(p)), StringComparer.Ordinal);
        // The restore's $HOME plan rides along: the real $HOME read-only in the first slot.
        Assert.NotNull(plan.RestoreHome);
        Assert.Equal(Trim(Home), Trim(plan.ReadOnlyPaths[0]));
        Assert.True(Path.IsPathFullyQualified(plan.BubblewrapPath), plan.BubblewrapPath);
    }

    [Fact]
    public async Task WithoutBwrapOnThePath_ThePlanIsASandboxProblemAndNoSandboxAsync()
    {
        ToolProblem refusal = await _fixture.RefusedPlanAsync(PathWithoutBwrap());

        Assert.Contains("bubblewrap is missing", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AUserOwnedBwrapFirstOnThePath_IsRefusedAsASandboxProblemAsync()
    {
        ToolProblem refusal = await _fixture.RefusedPlanAsync(_fixture.PathWithAPlanted());

        Assert.Contains(Path.Combine(Root, "bin-planted"), refusal.Message, StringComparison.Ordinal);
    }

    // Profile mode: the graph read is planned from the profile request itself, so the policy packages and the inject's
    // gate-written files are bound read-only there, as in the restore - the read executes repository targets that could
    // otherwise rewrite the policy the build loads.
    [Fact]
    public async Task InProfileMode_TheGraphReadsPlanBindsThePolicyPackagesAndTheInjectFilesReadOnlyAsync()
    {
        await _fixture.RequireBwrapAsync();
        using EnvironmentScope scope = new(("HOME", Home));
        string package = Directory.CreateDirectory(Path.Combine(TempRoot, "policy", "sy11a.analyzers", "1.0.0")).FullName;
        string injectFile = WriteFile(Path.Combine(TempRoot, "sy11a.inject.props"), "<Project />");
        string globalConfig = WriteFile(Path.Combine(TempRoot, "inject", "sy11a.inject.globalconfig"), "is_global = true\n");
        string demotedMain = WriteFile(Path.Combine(TempRoot, "demoted-main", "main.globalconfig"), "is_global = true\n");
        string demotedTests = WriteFile(Path.Combine(TempRoot, "demoted-tests", "tests.globalconfig"), "is_global = true\n");
        string banned = WriteFile(Path.Combine(TempRoot, "banned", "BannedSymbols.txt"), "T:System.Console\n");
        string profileDirectory = Directory.CreateDirectory(Path.Combine(TempRoot, "profile")).FullName;
        PolicyResolution policy = new([new ResolvedPackage(new PolicyPackage("sy11a.analyzers", "1.0.0"), package, [], [])], []);
        BuildRequest request = Request(WriteProject("App", Project), policy: policy) with
        {
            InjectFile = injectFile,
            InjectGlobalConfigPath = globalConfig,
            InjectDemotedMainConfigPath = demotedMain,
            InjectDemotedTestProjectsConfigPath = demotedTests,
            InjectBannedSymbolsCopyPath = banned,
        };
        string runDirectory = Directory.CreateDirectory(Path.Combine(TempRoot, "graph-read", "reads")).FullName;

        (BuildSandbox? sandbox, ToolProblem? problem) = await BuildSandboxStage.PrepareRestorePlanAsync(request, runDirectory, Token);

        Assert.Null(problem);
        BuildSandbox plan = Assert.IsType<BuildSandbox>(sandbox);
        string[] readOnly = [package, injectFile, globalConfig, Path.GetDirectoryName(demotedMain)!, Path.GetDirectoryName(demotedTests)!, Path.GetDirectoryName(banned)!, profileDirectory];
        Assert.All(readOnly, path => AssertContainsPath(path, plan.ReadOnlyPaths));
        Assert.All(readOnly, path => Assert.DoesNotContain(Trim(path), plan.WritablePaths.Select(p => Trim(p)), StringComparer.Ordinal));
        Assert.NotEmpty(readOnly);
        AssertContainsPath(runDirectory, plan.WritablePaths);
    }

    private static string WriteFile(string path, string content)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    // Every graph directory of one load is a child of the load's own writable run directory:
    // <TempRoot>/graph-read-<guid>/reads/<name>.
    [Fact]
    public async Task DirectoryFor_IsUnderTheLoadsOwnReadsDirectoryInTheTempRootAsync()
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", Home), ("PATH", PathWithoutBwrap()));

        SandboxedGraphRead read = await SandboxedGraphRead.PrepareAsync(Request(WriteProject("App", Project)), Token);

        string directory = read.DirectoryFor("full-graph");
        string reads = Path.GetDirectoryName(directory)!;
        Assert.Equal("full-graph", Path.GetFileName(directory));
        Assert.Equal("reads", Path.GetFileName(reads));
        Assert.Matches("^graph-read-[0-9a-f]{32}$", Path.GetFileName(Path.GetDirectoryName(reads)));
        Assert.Equal(Trim(TempRoot), Trim(Path.GetDirectoryName(Path.GetDirectoryName(reads))!));
        Assert.True(Directory.Exists(reads), "the load's reads directory was not created");
        Assert.Equal(Path.GetDirectoryName(read.DirectoryFor("ref-1")), reads);
    }

    // Two loads never share a run directory.
    [Fact]
    public async Task TwoLoads_GetTwoReadsDirectoriesAsync()
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", Home), ("PATH", PathWithoutBwrap()));
        BuildRequest request = Request(WriteProject("App", Project));

        SandboxedGraphRead first = await SandboxedGraphRead.PrepareAsync(request, Token);
        SandboxedGraphRead second = await SandboxedGraphRead.PrepareAsync(request, Token);

        Assert.NotEqual(first.DirectoryFor("g"), second.DirectoryFor("g"), StringComparer.Ordinal);
    }

    // On Linux a sandbox that cannot be provided is the read's failure under the sandbox's own id, before any repository code
    // ran: nothing is written into the graph directory.
    [Fact]
    public async Task ASandboxProblem_FailsTheReadAsSandboxNotAsAGraphFailureAsync()
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", Home), ("PATH", PathWithoutBwrap()));
        string target = WriteProject("App", Project);
        SandboxedGraphRead read = await SandboxedGraphRead.PrepareAsync(Request(target), Token);
        string graphDirectory = read.DirectoryFor("full-graph");

        AffectedException ex = await Assert.ThrowsAsync<AffectedException>(async () => await read.ReadAsync(target, graphDirectory, Token));

        Assert.Equal("SY-SANDBOX", ex.RuleId);
        Assert.False(ex.IsGraphFailure);
        Assert.Contains("bubblewrap is missing", ex.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(graphDirectory) && Directory.EnumerateFileSystemEntries(graphDirectory).Any(), "the refused read wrote into its graph directory");
    }

    // The sandboxed read is the same read: the same target, arguments and outputs give the same graph as the host read.
    [Fact]
    public async Task OnABwrapHost_TheSandboxedReadGivesTheSameGraphAsTheHostReadAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();
        (string app, BuildRequest request, ProjectGraph host) = await AppWithLibAndItsHostGraphAsync();

        SandboxedGraphRead read = await SandboxedGraphRead.PrepareAsync(request, Token);
        ProjectGraph sandboxed = await read.ReadAsync(app, read.DirectoryFor("graph"), Token);

        AssertTheSameGraph(host, sandboxed);
        Assert.Contains(Path.Combine(Repository, "Lib", "Lib.csproj"), sandboxed.DirectReferences(app), StringComparer.Ordinal);
    }

    // Linux, the fixture HOME and a PATH with no bwrap: the decision finds none and fails closed.
    private EnvironmentScope HomeWithoutBwrap()
    {
        RequireLinux();
        return new EnvironmentScope(("HOME", Home), ("PATH", PathWithoutBwrap()));
    }

    private BuildRequest AppRequest(string content) => _fixture.AppRequest(content);

    // App referencing Lib, with the graph a direct host read gives for App.
    private async Task<(string App, BuildRequest Request, ProjectGraph Host)> AppWithLibAndItsHostGraphAsync()
    {
        _ = WriteProject("Lib", Project);
        string app = WriteProject("App", ProjectWithLib);
        BuildRequest request = Request(app);
        ProjectGraph host = await ProjectGraphReader.RunAsync(app, Path.Combine(Root, "host-graph"), request.TargetsPath, Repository, request.DotnetPath, Token);
        Assert.NotEmpty(host.Projects);
        return (app, request, host);
    }

    private static void AssertTheSameGraph(ProjectGraph expected, ProjectGraph actual)
    {
        Assert.Equal(expected.Projects.Order(StringComparer.Ordinal), actual.Projects.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.All(expected.Projects, project =>
            Assert.Equal(expected.DirectReferences(project).Order(StringComparer.Ordinal), actual.DirectReferences(project).Order(StringComparer.Ordinal), StringComparer.Ordinal));
    }

    // The closure walk's input: App's graph with its one reference, Lib, which the expected set does not hold yet.
    private (ProjectGraph Graph, HashSet<string> Expected, string App) ClosureWalkInput()
    {
        string lib = WriteProject("Lib", Project);
        string app = WriteProject("App", ProjectWithLib);
        ProjectGraph graph = new(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [app] = [lib] });
        return (graph, [with(StringComparer.Ordinal), app], app);
    }

    // --full: the sandbox the graph read cannot run without is the run's SY-SANDBOX report, exit 2, with no retry.
    [Fact]
    public async Task FullMode_ASandboxProblemIsTheSandboxReportWithoutARetryAsync()
    {
        using EnvironmentScope scope = HomeWithoutBwrap();

        (CheckReport report, string stderr) = await LoadFullAsync(AppRequest(Project));

        Assert.Equal(["SY-SANDBOX"], report.Problems.Select(p => p.Id), StringComparer.Ordinal);
        Assert.Equal("full", report.Run?.Mode);
        Assert.DoesNotContain("retrying after", stderr, StringComparison.Ordinal);
    }

    // --affected: the same refusal comes out of the affected graph load under the sandbox's id, unretried, and the mode's
    // failure report carries that id.
    [Fact]
    public async Task AffectedMode_ASandboxProblemIsTheSandboxReportWithoutARetryAsync()
    {
        using EnvironmentScope scope = HomeWithoutBwrap();

        (AffectedException ex, string stderr) = await LoadAffectedAsync(AppRequest(Project));

        Assert.Equal("SY-SANDBOX", ex.RuleId);
        Assert.DoesNotContain("retrying after", stderr, StringComparison.Ordinal);
        CheckReport report = CheckPipeline.BuildGraphTargetFailureReport("affected", ex, Repository, selfPolicy: false);
        Assert.Equal(["SY-SANDBOX"], report.Problems.Select(p => p.Id), StringComparer.Ordinal);
        Assert.Equal(2, report.ExitCode);
        Assert.Equal("affected", report.Run?.Mode);
    }

    // An ordinary read failure inside a working sandbox (a project file MSBuild cannot load) is still the graph failure: one
    // retry, then SY-GRAPH.
    [Fact]
    public async Task OnABwrapHost_AnOrdinaryReadFailureIsRetriedOnceAndReportedAsAGraphFailureAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();

        (CheckReport report, string stderr) = await LoadFullAsync(AppRequest(BrokenProject));

        Assert.Equal(["SY-GRAPH"], report.Problems.Select(p => p.Id), StringComparer.Ordinal);
        Assert.Equal(1, Occurrences(stderr, "retrying after: SY-GRAPH"));
    }

    [Fact]
    public async Task OnABwrapHost_AnOrdinaryAffectedReadFailureIsRetriedOnceAndIsAGraphFailureAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();

        (AffectedException ex, string stderr) = await LoadAffectedAsync(AppRequest(BrokenProject));

        Assert.True(ex.IsGraphFailure);
        Assert.Equal(1, Occurrences(stderr, "retrying after: SY-GRAPH"));
    }

    // The --full load of `request`: its failure report (exit 2) and what the load wrote to stderr.
    private static async Task<(CheckReport Report, string Stderr)> LoadFullAsync(BuildRequest request)
    {
        ExpectedProjects? loaded = null;

        string stderr = await CaptureStderrAsync(async () => loaded = await CheckPipeline.LoadExpectedProjectsAsync(request, Token));

        CheckReport report = Assert.IsType<CheckReport>(Assert.IsType<ExpectedProjects>(loaded).Failure);
        Assert.Equal(2, report.ExitCode);
        return (report, stderr);
    }

    // The affected graph load of `request`: the failure it throws and what it wrote to stderr.
    private static async Task<(AffectedException Exception, string Stderr)> LoadAffectedAsync(BuildRequest graphRequest)
    {
        BuildRequest request = graphRequest with
        {
            RunInfoTemplate = new CheckRunInfo("affected", BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: null),
        };
        AffectedException? thrown = null;

        string stderr = await CaptureStderrAsync(async () =>
            thrown = await Assert.ThrowsAsync<AffectedException>(async () => await CheckPipeline.LoadGraphWithRetryAsync(request, "graph", Token)));

        return (Assert.IsType<AffectedException>(thrown), stderr);
    }

    // The closure walk of the affected run's full fallback reads in the sandbox too: without one it stops as SY-SANDBOX.
    [Fact]
    public async Task TheClosureWalk_ASandboxProblemIsTheSandboxReportAsync()
    {
        RequireLinux();
        using EnvironmentScope scope = new(("HOME", Home), ("PATH", PathWithoutBwrap()));
        (ProjectGraph graph, HashSet<string> expected, string app) = ClosureWalkInput();

        CheckReport report = Assert.IsType<CheckReport>(await CheckPipeline.TryExtendExpectedByReferencesAsync(graph, expected, Request(app), Token));

        Assert.Equal(["SY-SANDBOX"], report.Problems.Select(p => p.Id), StringComparer.Ordinal);
    }

    // Past the restore, right before the build: the targets the build would import are checked against the embedded manifest.
    // A targets name the manifest has no entry for is SY-MANIFEST and a copy with other bytes SY-TRUST; either way exit 2 and
    // no build reaches the compiler.
    [Theory]
    [InlineData("other.targets", false, "SY-MANIFEST")]
    [InlineData(LintTargets, true, "SY-TRUST")]
    public async Task PastTheRestore_TargetsTheManifestDoesNotVouchFor_StopTheRunBeforeAnyBuildAsync(string targetsName, bool tamper, string expectedId)
    {
        await _fixture.RequireBwrapAsync();
        using EnvironmentScope scope = new(("HOME", Home));
        string app = WriteProject("App", Project);
        await File.WriteAllTextAsync(Path.Combine(Repository, "App", "Directory.Build.targets"), CountBuildTargets, Token);
        string targets = CopyLintTargets(targetsName);
        if (tamper)
        {
            await File.AppendAllTextAsync(targets, "<!-- tampered -->\n", Token);
        }

        BuildRequest request = Request(app, targets);
        SandboxPreparation preparation = await BuildSandboxStage.PrepareAsync(request, Path.Combine(TempRoot, "build"), Token);

        ToolProblem problem = Assert.IsType<ToolProblem>(preparation.Problem);
        Assert.True(string.Equals(expectedId, problem.Id, StringComparison.Ordinal), problem.Id + ": " + problem.Message);
        Assert.Contains(targetsName, problem.Message, StringComparison.Ordinal);

        string secondTempRoot = Directory.CreateDirectory(Path.Combine(Root, "temp-2")).FullName;
        CheckReport report = await CheckPipeline.BuildAndReportAsync(request with { TempRoot = secondTempRoot }, Token);
        Assert.Equal(2, report.ExitCode);
        Assert.Equal([expectedId], report.Problems.Select(p => p.Id), StringComparer.Ordinal);
        Assert.False(File.Exists(Path.Combine(Repository, "App", "builds.txt")), "a build ran past the gate-files check");
    }

    // #1379: a run temp root inside the repository - a writable bind of the restore and the build sandboxes - is refused before
    // the restore's throwaway tree is made and before any sandboxed step runs: the preparation's SY-SANDBOX problem, never an
    // exception that escapes it.
    [Fact]
    public async Task OnABwrapHost_ATempRootInsideTheRepository_IsTheSandboxPreparationsSandboxProblemAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();
        string tempRoot = Directory.CreateDirectory(Path.Combine(Repository, "tmp", "sy11a-lint-run")).FullName;
        BuildRequest request = AppRequest(Project) with { TempRoot = tempRoot };

        SandboxPreparation preparation = await BuildSandboxStage.PrepareAsync(request, Path.Combine(tempRoot, "build"), Token);

        ToolProblem problem = Assert.IsType<ToolProblem>(preparation.Problem);
        Assert.Equal("SY-SANDBOX", problem.Id);
        Assert.StartsWith($"the run's temp root {tempRoot} is or lies under the repository {Repository},", problem.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(tempRoot, "restore-home")), "the throwaway tree was created under a refused temp root");
    }

    // The graph read's plan is the restore's, so the same placement is its SY-SANDBOX problem too.
    [Fact]
    public async Task OnABwrapHost_ATempRootInsideTheRepository_IsTheGraphReadsSandboxProblemAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();
        string tempRoot = Directory.CreateDirectory(Path.Combine(Repository, "tmp", "sy11a-lint-run")).FullName;
        string runDirectory = Directory.CreateDirectory(Path.Combine(tempRoot, "reads")).FullName;

        (BuildSandbox? sandbox, ToolProblem? problem) = await BuildSandboxStage.PrepareRestorePlanAsync(
            AppRequest(Project) with { TempRoot = tempRoot }, runDirectory, Token, supportedPlatform: true);

        Assert.Null(sandbox);
        Assert.Equal("SY-SANDBOX", problem?.Id);
        Assert.StartsWith($"the run's temp root {tempRoot} is or lies under the repository {Repository},", problem?.Message, StringComparison.Ordinal);
    }
}
