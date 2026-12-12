using System.Reflection;
using System.Runtime.Versioning;
using Sy11a.Arch.Tests;
using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// The build step of an affected run, end to end through a stand-in for `dotnet` (#1184, FakeDotnetBuild). BuildSelection.RunAsync
// starts the build as a process; a shell script takes its place, logs the arguments of every invocation and plants the evidence
// record the build logger would have written at the record path it was handed. What the script saw is what a build would have
// seen: which steps ran, in which order, with which kind arguments, and what the run did with the records afterwards. Since
// #1369 S4-2b the steps run in the gate's tool load sandbox (FakeDotnetBuild says how); the isolation rows of that sandbox
// live in BuildStepIsolationProcessTests.
[SupportedOSPlatform("linux")]
public sealed class BuildSelectionRunProcessTests : IDisposable
{
    private const string StepDirectoryPrefix = "sy11a-test-build-";

    private readonly FakeDotnetBuild _build = new();

    public void Dispose() => _build.Dispose();

    private static bool HasArgument(string call, string argument) => call.Split(' ').Contains(argument, StringComparer.Ordinal);

    private static string Target(string call) => call.Split(' ')[1];

    private static string RecordPathArgument(string call) => call[(call.LastIndexOf(';', StringComparison.Ordinal) + 1)..];

    // #1369 S4-2b: each step's logger writes into the `build` folder of the step's own run directory, under the record's
    // name: never into the run's temp root.
    private void AssertRecordArguments(string[] calls)
    {
        Assert.NotEmpty(calls);
        for (int index = 0; index < calls.Length; index++)
        {
            string record = RecordPathArgument(calls[index]);
            string folder = Path.GetDirectoryName(record)!;
            Assert.Equal(FakeDotnetBuild.RecordName(index + 1), Path.GetFileName(record), StringComparer.Ordinal);
            Assert.Equal("build", Path.GetFileName(folder), StringComparer.Ordinal);
            Assert.StartsWith(StepDirectoryPrefix, Path.GetFileName(Path.GetDirectoryName(folder)), StringComparison.Ordinal);
            Assert.False(PathHelper.EqualsOrUnder(record, _build.TempRoot, StringComparison.Ordinal), "the step wrote its record into the temp root: " + record);
        }
    }

    [Fact]
    public async Task A_run_without_per_project_targets_builds_the_entry_target_once_with_the_evidence_kind_and_indexes_its_recordAsync()
    {
        string app = _build.ProjectPath("App");
        _build.PlantRecord(1, app);

        (BuildSelectionResult result, string[] calls) = await _build.BuildAsync(perProjectTargets: null, forced: null);

        string call = Assert.Single(calls);
        Assert.Equal(_build.EntryTarget, Target(call));
        Assert.True(HasArgument(call, "--no-incremental"));
        AssertRecordArguments(calls);
        Assert.Null(result.FailedBuild);
        Assert.Empty(result.EvidenceProblems);
        Assert.True(result.Evidence.TryGet(app, out _));
    }

    [Fact]
    public async Task Per_project_targets_without_a_forced_set_are_built_one_by_one_in_order_each_with_its_own_recordAsync()
    {
        string first = _build.ProjectPath("First");
        string second = _build.ProjectPath("Second");
        _build.PlantRecord(1, first);
        _build.PlantRecord(2, second);

        (BuildSelectionResult result, string[] calls) = await _build.BuildAsync([first, second], forced: null);

        Assert.Equal(2, calls.Length);
        Assert.Equal<string>([first, second], calls.Select(call => Target(call)), StringComparer.Ordinal);
        Assert.All(calls, static call => Assert.True(HasArgument(call, "--no-incremental")));
        AssertRecordArguments(calls);
        Assert.Empty(result.EvidenceProblems);
        Assert.True(result.Evidence.TryGet(first, out _));
        Assert.True(result.Evidence.TryGet(second, out _));
    }

    [Fact]
    public async Task A_forced_set_builds_the_entry_incrementally_once_then_rebuilds_each_forced_project_without_its_dependenciesAsync()
    {
        ForcedCscSet forced = _build.ForcedSetOf("Changed");
        string changed = _build.ProjectPath("Changed");
        Assert.Equal([changed], forced.Projects);
        _build.PlantRecord(1);
        _build.PlantRecord(2, changed);

        (BuildSelectionResult result, string[] calls) = await _build.BuildAsync([_build.ProjectPath("Selected.Tests")], forced);

        Assert.Equal(2, calls.Length);
        Assert.Equal(_build.EntryTarget, Target(calls[0]));
        Assert.False(HasArgument(calls[0], "--no-incremental"));
        Assert.False(HasArgument(calls[0], "-t:Rebuild"));
        Assert.Equal(changed, Target(calls[1]));
        Assert.True(HasArgument(calls[1], "-t:Rebuild"));
        Assert.True(HasArgument(calls[1], "--no-dependencies"));
        Assert.False(HasArgument(calls[1], "--no-incremental"));
        AssertRecordArguments(calls);
        Assert.Empty(result.EvidenceProblems);
        Assert.True(result.Evidence.TryGet(changed, out _));
    }

    [Fact]
    public async Task A_forced_project_whose_rebuild_left_no_csc_record_is_an_evidence_problem_and_the_index_stays_emptyAsync()
    {
        ForcedCscSet forced = _build.ForcedSetOf("Changed");
        _build.PlantRecord(1, _build.ProjectPath("Other"));
        _build.PlantRecord(2);

        (BuildSelectionResult result, _) = await _build.BuildAsync([_build.ProjectPath("Selected.Tests")], forced);

        Assert.Contains("no Csc record was produced for src/Changed/Changed.csproj", FakeDotnetBuild.SingleBuildLogProblem(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_build_is_returned_as_it_is_and_no_later_step_runsAsync()
    {
        string first = _build.ProjectPath("First");
        _build.PlantFailure(1, exitCode: 3);
        _build.PlantRecord(2, _build.ProjectPath("Second"));

        (BuildSelectionResult result, string[] calls) = await _build.BuildAsync([first, _build.ProjectPath("Second")], forced: null);

        _ = Assert.Single(calls);
        Assert.NotNull(result.FailedBuild);
        Assert.Equal(3, result.FailedBuild.ExitCode);
        Assert.Empty(result.EvidenceProblems);
        Assert.Empty(result.Evidence.Entries);
    }

    [Fact]
    public async Task A_record_the_reader_rejects_is_reported_and_stops_the_run_before_the_next_buildAsync()
    {
        _build.Plant("rec", 1, "{ not json");
        _build.PlantRecord(2, _build.ProjectPath("Second"));

        (BuildSelectionResult result, string[] calls) = await _build.BuildAsync([_build.ProjectPath("First"), _build.ProjectPath("Second")], forced: null);

        _ = Assert.Single(calls);
        _ = FakeDotnetBuild.SingleBuildLogProblem(result);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public async Task The_check_command_forces_csc_only_for_an_affected_run_with_per_project_targetsAsync(
        bool affected, bool perProject, bool forcesRebuild)
    {
        string changed = _build.ProjectPath("Changed");
        await File.WriteAllTextAsync(_build.CreatedProject("Changed"), FakeDotnetBuild.PlainProject, TestContext.Current.CancellationToken);
        AffectedRunInputs? inputs = affected ? FakeDotnetBuild.InputsOf(["src/Changed/Code.cs"], ["src/Changed/Changed.csproj"], [changed]) : null;
        List<string>? targets = perProject ? [_build.ProjectPath("Selected.Tests")] : null;
        _build.PlantRecord(1, changed);
        _build.PlantRecord(2, changed);

        // What this proves: `CheckCommand.ExecuteSelectedAsync` hands the per-project targets, the affected inputs and the run's
        // sandbox decision to the build step. The recorded dotnet calls are the evidence; the run may end after the build (no
        // real tests), and the report must carry no build, evidence or sandbox problem.
        List<ToolProblem> problems = await InvokeExecuteSelectedAsync(inputs, targets);

        string[] calls = _build.Calls;
        Assert.DoesNotContain(problems, static problem => problem.Id is "SY-BUILD" or "SY-BUILDLOG" or "SYT-PREFLIGHT");
        if (forcesRebuild)
        {
            Assert.Equal(2, calls.Length);
            Assert.False(HasArgument(calls[0], "--no-incremental"));
            Assert.True(HasArgument(calls[1], "-t:Rebuild"));
            return;
        }

        string call = Assert.Single(calls);
        Assert.True(HasArgument(call, "--no-incremental"));
        Assert.Equal(perProject ? _build.ProjectPath("Selected.Tests") : _build.EntryTarget, Target(call));
    }

    private async Task<List<ToolProblem>> InvokeExecuteSelectedAsync(AffectedRunInputs? inputs, List<string>? perProjectTargets)
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_build.Repository);
        Type contextType = typeof(CheckCommand).GetNestedType("ReportContext", BindingFlags.NonPublic)!;
        List<ToolProblem> problems = [];
        object context = Activator.CreateInstance(
            contextType,
            "affected", null, null, Array.Empty<RunProject>(), new List<Finding>(), problems, Path.Combine(_build.Root, "out", "check.sarif"), _build.Repository, null)!;
        MethodInfo method = typeof(CheckCommand).GetMethod("ExecuteSelectedAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.NotNull(method);
        object? task = method.Invoke(
            null,
            [_build.EntryTarget, perProjectTargets, inputs, new List<TestProject>(), context, _build.Repository, _build.Sandbox, _build.Script, _build.TempRoot, null, CheckRunOptions.Default, TestContext.Current.CancellationToken]);
        _ = await Assert.IsType<Task<int>>(task, exactMatch: false);
        return problems;
    }
}
