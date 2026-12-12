using System.Reflection;
using System.Text.Json;
using Sy11a.Gate;
using Sy11a.Gate.FileTree;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// N12 S1 (M2, M3): the run of a tier plan returns its outcome (the runs and the wall time) and keeps no state; the
// report sections read the wall time from the outcome; a run that is cancelled has no outcome, and the check command
// answers it with the report and exit 143 instead of an "internal error".
[Collection(ConsoleCollection.Name)]
public sealed class TierRunPlanOutcomeTests : IDisposable
{
    private const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;

    private readonly TempDirectory _repo = new();

    public void Dispose() => _repo.Dispose();

    private static TierRunPlan PlanOf(List<TestProject> selection)
        => TierRunPlan.Prepare(selection, new CheckRunOptions(Tiers: null, NoBuild: false));

    // Minor 7 (#1284 review): the plan carries the override as the parser handed it over; the guard waits on the
    // override when there is one and on the default otherwise. An override of exactly the default is still an override.
    [Theory]
    [InlineData(null, null, TestMemoryGuard.DefaultThresholdBytes)]
    [InlineData(2L * 1024 * 1024 * 1024, 2L * 1024 * 1024 * 1024, 2L * 1024 * 1024 * 1024)]
    [InlineData(TestMemoryGuard.DefaultThresholdBytes, TestMemoryGuard.DefaultThresholdBytes, TestMemoryGuard.DefaultThresholdBytes)]
    [InlineData(8L * 1024 * 1024 * 1024, 8L * 1024 * 1024 * 1024, 8L * 1024 * 1024 * 1024)]
    public void The_plan_carries_the_runs_memory_override(long? overrideBytes, long? expectedOverride, long expectedGuard)
    {
        CheckRunOptions options = new(Tiers: null, NoBuild: false, MemoryThresholdOverride: overrideBytes);

        TierRunPlan plan = TierRunPlan.Prepare([], options);

        Assert.Equal((expectedOverride, expectedGuard), (plan.MemoryThresholdOverride, plan.MemoryThresholdBytes));
    }

    // Minor 6: a project whose threshold the clamp changed is named in the run's notes, with the value it gave and the
    // value the run used. An unchanged value, or a project that gave none, is no note.
    [Fact]
    public void The_memory_notes_name_each_clamped_project_with_the_given_and_the_used_value()
    {
        TestProject low = MemoryProject("Low.Tests", usedMegabytes: 512, givenMegabytes: 100);
        TestProject high = MemoryProject("High.Tests", usedMegabytes: 16384, givenMegabytes: 99999);
        TestProject inRange = MemoryProject("InRange.Tests", usedMegabytes: 2048, givenMegabytes: 2048);
        TestProject none = MemoryProject("None.Tests", usedMegabytes: 6144, givenMegabytes: null);

        IReadOnlyList<AdvisorySignal> notes = PlanOf([low, inRange, high, none]).MemoryNotes();

        Assert.Equal(
            [
                new AdvisorySignal(
                    Kind: "SYT-MEMORY",
                    Path: "tests/Low.Tests/Low.Tests.csproj",
                    Line: 0,
                    Message: "the memory threshold of Low.Tests was clamped from 100 MB to 512 MB (the range is 512 MB to the total memory of the machine)",
                    Detail: null),
                new AdvisorySignal(
                    Kind: "SYT-MEMORY",
                    Path: "tests/High.Tests/High.Tests.csproj",
                    Line: 0,
                    Message: "the memory threshold of High.Tests was clamped from 99999 MB to 16384 MB (the range is 512 MB to the total memory of the machine)",
                    Detail: null),
            ],
            notes);
    }

    [Fact]
    public void A_run_whose_thresholds_are_all_in_range_has_no_memory_notes()
    {
        TierRunPlan plan = PlanOf([MemoryProject("A.Tests", usedMegabytes: 2048, givenMegabytes: 2048), MemoryProject("B.Tests", usedMegabytes: 6144, givenMegabytes: null)]);

        Assert.Empty(plan.MemoryNotes());
    }

    // A project the tier filter leaves out does not run, so its clamped threshold is no note of the run.
    [Fact]
    public void A_clamped_project_the_tier_filter_leaves_out_is_no_memory_note()
    {
        TestProject filtered = MemoryProject("Low.Tests", usedMegabytes: 512, givenMegabytes: 100);
        TierRunPlan plan = TierRunPlan.Prepare([filtered], new CheckRunOptions(Tiers: new TestTierFilter(["small"]), NoBuild: false));

        Assert.Empty(plan.MemoryNotes());
    }

    private static TestProject MemoryProject(string name, long usedMegabytes, long? givenMegabytes)
    {
        return TierFilterAndNoBuildTests.Project(name, "large") with
        {
            MemoryThresholdBytes = usedMegabytes * TestMemoryGuard.BytesPerMegabyte,
            MemoryThresholdGivenMegabytes = givenMegabytes,
        };
    }

    [Fact]
    public void The_plan_keeps_no_wall_time_field_and_its_run_returns_the_outcome()
    {
        Assert.Null(typeof(TierRunPlan).GetField("_wallTime", BindingFlags.NonPublic | BindingFlags.Instance));
        Assert.Null(typeof(TierRunPlan).GetMethod("RunAsync"));
        Assert.Equal(typeof(Task<TestRunOutcome?>), typeof(TierRunPlan).GetMethod("RunCatchingCancellationAsync")!.ReturnType);
    }

    [Fact]
    public void The_report_sections_read_the_wall_time_from_the_outcome_with_no_prior_run()
    {
        ProjectRun run = new("r1", "src/A/A.csproj", "small", TimeSpan.FromSeconds(5), []);
        TestRunOutcome outcome = new([run], TimeSpan.FromSeconds(7.25));

        string markdown = TierRunPlan.ReportSections(outcome, "full", CscEvidenceIndex.Empty, "/repo", TestContext.Current.CancellationToken);

        Assert.Contains("Wall time of the run: 7.25 s.", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_outcomes_of_one_plan_render_their_own_wall_time()
    {
        ProjectRun run = new("r1", "src/A/A.csproj", "small", TimeSpan.FromSeconds(5), []);

        string first = TierRunPlan.ReportSections(new TestRunOutcome([run], TimeSpan.FromSeconds(3)), "full", CscEvidenceIndex.Empty, "/repo", TestContext.Current.CancellationToken);
        string second = TierRunPlan.ReportSections(new TestRunOutcome([run], TimeSpan.FromSeconds(9)), "full", CscEvidenceIndex.Empty, "/repo", TestContext.Current.CancellationToken);

        Assert.Contains("Wall time of the run: 3.00 s.", first, StringComparison.Ordinal);
        Assert.Contains("Wall time of the run: 9.00 s.", second, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_of_an_empty_plan_returns_an_outcome_with_no_runs_and_a_wall_timeAsync()
    {
        TierRunPlan plan = PlanOf([]);

        TestRunOutcome? outcome = await plan.RunCatchingCancellationAsync(_repo.Path, "dotnet", touchedTestKeys: null, [], [], TestContext.Current.CancellationToken);

        Assert.NotNull(outcome);
        Assert.Empty(outcome.Runs);
        Assert.True(outcome.WallTime >= TimeSpan.Zero);
    }

    [Fact]
    public async Task The_catching_run_returns_the_outcome_when_it_is_not_cancelledAsync()
    {
        TierRunPlan plan = PlanOf([]);

        TestRunOutcome? outcome = await plan.RunCatchingCancellationAsync(_repo.Path, "dotnet", touchedTestKeys: null, [], [], TestContext.Current.CancellationToken);

        Assert.NotNull(outcome);
    }

    [Fact]
    public async Task The_catching_run_returns_null_when_the_run_is_cancelledAsync()
    {
        TierRunPlan plan = PlanOf([OneProject()]);
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        TestRunOutcome? outcome = await plan.RunCatchingCancellationAsync(_repo.Path, "dotnet", touchedTestKeys: null, [], [], cts.Token);

        Assert.Null(outcome);
    }

    [Fact]
    public async Task The_plain_run_still_throws_the_cancellation_of_the_runAsync()
    {
        TierRunPlan plan = PlanOf([OneProject()]);
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        TestRunSettings settings = new(plan.Parallel, new TestMemoryGuard(plan.MemoryThresholdBytes, new ManualTimeProvider()));

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await TestRunner.RunOutcomeAsync(plan.Running, _repo.Path, "dotnet", touchedTestKeys: null, [], [], settings, cts.Token));
    }

    // The check command's run of the tests and its report, for a run whose token is cancelled before it starts: the
    // exit code and what reached stdout and stderr.
    private async Task<(int Exit, string Stdout, string Stderr)> RunCancelledAsync(string output)
    {
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        await using StringWriter stdout = new();
        await using StringWriter stderr = new();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        List<TestProject> selection = [OneProject()];
        Type reportType = typeof(CheckCommand).GetNestedType("ReportContext", BindingFlags.NonPublic)!;
        object report = Activator.CreateInstance(
            reportType, "full", null, null, Array.Empty<RunProject>(), new List<Finding>(), new List<ToolProblem>(), output, _repo.Path, null)!;
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();
        try
        {
            object? task = typeof(CheckCommand).GetMethod("RunTestsAndReportAsync", PrivateStatic)!.Invoke(
                null, [report, selection, PlanOf(selection), null, CscEvidenceIndex.Empty, "dotnet", null, null, cts.Token]);
            int exit = await (Task<int>)task!;
            return (exit, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    [Fact]
    public async Task A_cancelled_run_writes_the_report_and_exits_143_without_an_internal_errorAsync()
    {
        string output = _repo.Combine("out.sarif");

        (int exit, _, string stderr) = await RunCancelledAsync(output);

        Assert.Equal(143, exit);
        Assert.True(File.Exists(output));
        Assert.DoesNotContain("internal error", stderr, StringComparison.Ordinal);

        // The report is not a clean one: it is an error report that carries the run's own SYT-TIMEOUT.
        using JsonDocument sarif = JsonDocument.Parse(await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken));
        JsonElement invocation = sarif.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0];
        Assert.Equal("error", invocation.GetProperty("properties").GetProperty("sy11a.status").GetString());
        Assert.False(invocation.GetProperty("executionSuccessful").GetBoolean());
        JsonElement notification = Assert.Single(invocation.GetProperty("toolExecutionNotifications").EnumerateArray().ToList());
        Assert.Equal("SYT-TIMEOUT", notification.GetProperty("descriptor").GetProperty("id").GetString());
        Assert.Contains("the run was cancelled before it finished", notification.GetProperty("message").GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    // N12 run-report-cancel: a report of an earlier run is on disk at the output path, and this run's write is refused
    // (a directory on the way is a link inside the repository). The file on disk is not this run's report: the run
    // answers with the tool failure, not with the SIGTERM code of a report that landed.
    [Fact]
    public async Task A_cancelled_run_whose_write_is_refused_exits_2_even_with_an_earlier_report_at_the_pathAsync()
    {
        string stale = _repo.WriteFile(Path.Combine("earlier", "out.sarif"), "{\"earlier\": true}");
        _ = Directory.CreateSymbolicLink(_repo.Combine("reports"), _repo.Combine("earlier"));
        string output = _repo.Combine("reports", "out.sarif");
        Assert.True(File.Exists(output));

        (int exit, string stdout, string stderr) = await RunCancelledAsync(output);

        Assert.Equal(2, exit);
        Assert.StartsWith("sarif: none (" + TreeWriteMessages.LinkReason, ReportRefusal.LastLine(stdout), StringComparison.Ordinal);
        Assert.Contains("SY-WORKSPACE", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("internal error", stderr, StringComparison.Ordinal);
        Assert.Equal("{\"earlier\": true}", await File.ReadAllTextAsync(stale, TestContext.Current.CancellationToken));
    }

    private TestProject OneProject()
        => TierFilterAndNoBuildTests.Project("S1.Tests", "small", _repo.Combine("S1.Tests", "bin", "S1.Tests.dll"));
}
