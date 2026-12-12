using System.Reflection;
using System.Text.Json.Nodes;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Workspace;

namespace Sy11a.Gate.Tests;

[Collection(ConsoleCollection.Name)]
public sealed class WorkspaceRunnerTests : IDisposable
{
    private static readonly Assembly _versionAssembly = typeof(WorkspaceArguments).Assembly;

    private static readonly Func<Exception, ProfileProblem?> _noMapping = static _ => null;

    private readonly TempDirectory _repository = new();

    private readonly ArchReportWorkspace _workspace = new();

    public WorkspaceRunnerTests()
    {
        // The rows run the host's real git, which the ownership check of git judges (#1042).
        OwnershipReadSeam.SetRootOwned();
    }

    public void Dispose()
    {
        OwnershipReadSeam.Reset();
        _repository.Dispose();
        _workspace.Dispose();
    }

    [Fact]
    public async Task RunAsync_MissingWorkspace_SaysSoOnStderrReturnsTwoAndSkipsTheBodyAsync()
    {
        string missing = _workspace.Combine("absent");
        TestWorkspaceAction action = new(_noMapping);

        ConsoleRun run = await ConsoleRedirect.RunAsync(Invocation(missing, baseArg: null, action));

        Assert.Equal(CheckExitCodes.ToolFailure, run.ExitCode);
        Assert.Equal("sy11a-arch: workspace not found: " + missing + Environment.NewLine, run.Error);
        Assert.Empty(run.Output);
        Assert.Null(action.Call);
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public async Task RunAsync_InvalidGateJson_ReportsSyWorkspaceAsync()
    {
        _ = _workspace.WriteFile("gate.json", "{");
        TestWorkspaceAction action = new(_noMapping);

        ConsoleRun run = await ConsoleRedirect.RunAsync(Invocation(_workspace.Path, baseArg: null, action));

        Assert.Equal(CheckExitCodes.ToolFailure, run.ExitCode);
        Assert.Null(action.Call);
        JsonNode problem = ArchReportWorkspace.SingleProblem(await _workspace.ReadSingleReportAsync());
        Assert.Equal("SY-WORKSPACE", (string?)problem["id"]);
        Assert.Contains("invalid gate.json", (string?)problem["message"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_BodyThrowsAffectedException_ReportsSyGitAsync()
    {
        _ = await RunFailingBodyAsync(new AffectedException("no merge base"), _noMapping);

        JsonObject report = await _workspace.ReadSingleReportAsync();
        Assert.Equal("base", (string?)report["baseRef"]);
        ArchReportWorkspace.AssertSingleProblem(report, "SY-GIT", "no merge base");
    }

    [Fact]
    public async Task RunAsync_BodyThrowsAMappedToolException_ReportsTheMappedProblemAsync()
    {
        Exception? seen = null;
        InvalidDataException thrown = new("manifest is broken");

        ConsoleRun run = await RunFailingBodyAsync(thrown, ex =>
        {
            seen = ex;
            return ex is InvalidDataException ? new ProfileProblem("SY-MANIFEST", ex.Message) : null;
        });

        Assert.Same(thrown, seen);
        Assert.Empty(run.Error);
        ArchReportWorkspace.AssertSingleProblem(await _workspace.ReadSingleReportAsync(), "SY-MANIFEST", "manifest is broken");
    }

    [Fact]
    public async Task RunAsync_BodyThrowsAnUnmappedException_ReportsSyInternalAndDumpsItOnStderrAsync()
    {
        ConsoleRun run = await RunFailingBodyAsync(new InvalidOperationException("boom"), _noMapping);

        Assert.StartsWith("sy11a-arch: internal error: System.InvalidOperationException: boom" + Environment.NewLine, run.Error, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException: boom" + Environment.NewLine + "   at ", run.Error, StringComparison.Ordinal);
        ArchReportWorkspace.AssertSingleProblem(await _workspace.ReadSingleReportAsync(), "SY-INTERNAL", "an unexpected exception aborted the run; see stderr for details");
    }

    [Fact]
    public async Task RunAsync_BodyIsCancelled_TheCancellationPropagatesAsync()
    {
        await CreateValidWorkspaceAsync();

        TestWorkspaceAction action = new(_noMapping) { Failure = new OperationCanceledException() };

        _ = await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await ConsoleRedirect.RunAsync(Invocation(_workspace.Path, baseArg: null, action)));

        Assert.False(Directory.Exists(_workspace.Reports));
    }

    [Fact]
    public async Task RunAsync_HappyPath_ReturnsTheBodysExitCodeAndPassesTheTargetBranchAsTheBaseRefAsync()
    {
        await CreateValidWorkspaceAsync();
        TestWorkspaceAction action = new(_noMapping) { ExitCode = 7 };

        ConsoleRun run = await ConsoleRedirect.RunAsync(Invocation(_workspace.Path, baseArg: null, action));

        Assert.Equal(7, run.ExitCode);
        BodyCall? call = action.Call;
        Assert.NotNull(call);
        Assert.Equal(Path.GetFullPath(_workspace.Path), call.WorkspaceFullPath);
        Assert.Equal("base", call.Settings.TargetBranch);
        Assert.Equal(Path.GetFullPath(_repository.Path), call.Settings.Repository);
        Assert.Equal("base", call.BaseRef);
        Assert.Equal(WorkspaceEngine.VersionOf(_versionAssembly), call.ToolVersion);
        Assert.False(Directory.Exists(_workspace.Reports));
    }

    [Fact]
    public async Task RunAsync_HappyPath_BaseArgOverridesTheTargetBranchAsync()
    {
        await CreateValidWorkspaceAsync();
        TestWorkspaceAction action = new(_noMapping);

        ConsoleRun run = await ConsoleRedirect.RunAsync(Invocation(_workspace.Path, "origin/release", action));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("origin/release", action.Call?.BaseRef);
    }

    [Fact]
    public async Task RunAsync_RelativeWorkspace_HandsTheBodyTheFullPathAsync()
    {
        await CreateValidWorkspaceAsync();
        string relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), _workspace.Path);
        TestWorkspaceAction action = new(_noMapping);

        _ = await ConsoleRedirect.RunAsync(Invocation(relative, baseArg: null, action));

        Assert.Equal(Path.GetFullPath(_workspace.Path), action.Call?.WorkspaceFullPath);
    }

    // The action's run over the workspace and the base, the call a row hands ConsoleRedirect.RunAsync.
    private static Func<Task<int>> Invocation(string workspace, string? baseArg, TestWorkspaceAction action)
        => async () => await action.InvokeAsync(new WorkspaceArguments(workspace, baseArg), TestContext.Current.CancellationToken);

    // Runs over a valid workspace with a body that throws `thrown`, and checks that the run ends with the tool-failure exit code.
    private async Task<ConsoleRun> RunFailingBodyAsync(Exception thrown, Func<Exception, ProfileProblem?> mapToolException)
    {
        await CreateValidWorkspaceAsync();
        ConsoleRun run = await ConsoleRedirect.RunAsync(Invocation(_workspace.Path, baseArg: null, new TestWorkspaceAction(mapToolException) { Failure = thrown }));
        Assert.Equal(CheckExitCodes.ToolFailure, run.ExitCode);
        return run;
    }

    // A git work-tree root with a solution file, and a valid gate.json in the workspace (outside the repository) that names it.
    private async Task CreateValidWorkspaceAsync()
    {
        _ = _repository.WriteFile("Fixture.slnx", "<Solution />\n");
        _ = await GitChanges.RunGitAsync(_repository.Path, ["init", "-q"], hint: string.Empty, tempIndex: null, TestContext.Current.CancellationToken);
        JsonObject gate = new()
        {
            ["repository"] = _repository.Path,
            ["targetBranch"] = "base",
            ["build"] = new JsonObject { ["tool"] = "dotnet", ["solution"] = "Fixture.slnx" },
            ["engine"] = new JsonObject { ["version"] = WorkspaceEngine.VersionOf(_versionAssembly) },
        };
        _ = _workspace.WriteFile("gate.json", gate.ToJsonString());
    }

    private sealed record BodyCall(string WorkspaceFullPath, WorkspaceSettings Settings, string BaseRef, string ToolVersion);

    // The command of the rows: the three hooks of the shared prologue faked. The arguments are the input itself, the mapper is
    // the row's, and the body records what the prologue handed it, then throws the row's failure or answers the row's exit code.
    private sealed class TestWorkspaceAction(Func<Exception, ProfileProblem?> mapper)
        : WorkspaceAction<WorkspaceArguments>(ArchReportWorkspace.Tool, ArchReportWorkspace.ErrorReport(), _versionAssembly)
    {
        public BodyCall? Call { get; private set; }

        public int ExitCode { get; init; }

        public Exception? Failure { get; init; }

        protected override WorkspaceArguments ReadArguments(WorkspaceArguments input) => input;

        protected override ProfileProblem? MapToolException(Exception exception) => mapper(exception);

        protected override async Task<int> RunToolAsync(string workspaceFullPath, WorkspaceSettings settings, string baseRef, string toolVersion, CancellationToken ct)
        {
            Call = new BodyCall(workspaceFullPath, settings, baseRef, toolVersion);
            if (Failure is not null)
            {
                throw Failure;
            }

            await Task.Yield();
            return ExitCode;
        }
    }
}
