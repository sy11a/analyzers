using System.Reflection;
using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// m-3 (#1087): the seam rows of the prepared tier plan. Each pins one call site; the value read is load-bearing.
[Collection(ConsoleCollection.Name)]
public sealed class TierSeamTests : IDisposable
{
    private const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;

    private static readonly string[] _runningNames = ["S1.Tests", "S2.Tests"];
    private static readonly Type _planType = typeof(TierRunPlan);
    private static readonly Type _reportType = typeof(CheckCommand).GetNestedType("ReportContext", BindingFlags.NonPublic)!;

    private readonly TempDirectory _repo = new();

    public void Dispose() => _repo.Dispose();

    // The prepared plan of a selection under the options, as the run prepares it.
    private static object Plan(List<TestProject> selection, TestTierFilter? tiers, bool noBuild = false)
        => _planType.GetMethod("Prepare")!.Invoke(null, [selection, new CheckRunOptions(tiers, noBuild)])!;

    private static List<TestProject> RunningOf(object plan)
        => (List<TestProject>)_planType.GetProperty("Running")!.GetValue(plan)!;

    private static T Read<T>(object report, string property)
        => (T)_reportType.GetProperty(property)!.GetValue(report)!;

    private static TestTierFilter? FilterOf(string? tiers)
    {
        if (tiers is null)
        {
            return null;
        }

        return tiers.Contains(',', StringComparison.Ordinal)
            ? new TestTierFilter(TestTierFilter.ValidTiers)
            : TierFilterAndNoBuildTests.ParseFilter(tiers);
    }

    private object NewReport()
    {
        return Activator.CreateInstance(
            _reportType, "affected", null, null, Array.Empty<RunProject>(), new List<Finding>(), new List<ToolProblem>(), _repo.Combine("out.sarif"), _repo.Path, null)!;
    }

    // One changed method of cyclomatic complexity 10 with no small test: SYT-COMPLEX when the rules are checked.
    private (AffectedRunInputs Inputs, CscEvidenceIndex Index, ProjectRun[] Runs) ComplexMethodRun()
        => MethodRiskReportTests.BigSourceRun(_repo, "shared/S.cs", MethodRiskReportTests.WholeFiles("shared/S.cs"));

    // MethodRiskReport.cs:124 (`rulesChecked` handed to the evaluator): the same method is a finding only when the
    // rules are checked; a revert to a constant `true` turns the two not-checked rows into findings.
    [Theory]
    [InlineData(false, null, false, 1)]
    [InlineData(false, "small", true, 0)]
    [InlineData(true, null, false, 0)]
    [InlineData(false, "small", false, 1)]
    public void The_evaluator_judges_a_changed_method_only_when_the_rules_are_checked(bool noBuild, string? tiers, bool excludes, int expectedComplex)
    {
        (AffectedRunInputs inputs, CscEvidenceIndex index, ProjectRun[] runs) = ComplexMethodRun();
        List<Finding> findings = [];
        List<ToolProblem> problems = [];

        MethodRiskReport.Evaluate(inputs, runs, index, _repo.Path, findings, problems, TestContext.Current.CancellationToken, noBuild, FilterOf(tiers), excludes);

        Assert.Empty(problems);
        Assert.Equal(expectedComplex, findings.Count(static f => f.RuleId is "SYT-COMPLEX"));
    }

    // CheckCommand.cs:719 (the plan's three values reach the rules): the plan decides, with the same method and run.
    [Theory]
    [InlineData(null, false, 1)]
    [InlineData("small", false, 0)]
    [InlineData(null, true, 0)]
    public void The_rules_of_the_run_read_the_values_of_the_prepared_plan(string? tiers, bool noBuild, int expectedComplex)
    {
        (AffectedRunInputs inputs, CscEvidenceIndex index, ProjectRun[] runs) = ComplexMethodRun();
        object plan = Plan(TierFilterAndNoBuildTests.Selection(), FilterOf(tiers), noBuild);
        object report = NewReport();

        _ = typeof(CheckCommand).GetMethod("EvaluateMethodRiskRules", PrivateStatic)!.Invoke(
            null, [report, inputs, runs, index, plan, TestContext.Current.CancellationToken]);

        Assert.Equal(expectedComplex, Read<List<Finding>>(report, "Findings").Count(static f => f.RuleId is "SYT-COMPLEX"));
    }

    // CheckCommand.cs:691 (the plan's values reach the not-checked entries).
    [Theory]
    [InlineData("small", false, "measured on small only; the full-tier run checks them")]
    [InlineData(null, true, TierFilterAndNoBuildTests.NoBuildReason)]
    [InlineData(null, false, null)]
    [InlineData("small,medium,large", false, null)]
    public void The_not_checked_entries_of_the_run_read_the_values_of_the_prepared_plan(string? tiers, bool noBuild, string? reason)
    {
        object plan = Plan(TierFilterAndNoBuildTests.Selection(), FilterOf(tiers), noBuild);
        object report = NewReport();
        Type downgrade = typeof(CheckCommand).GetNestedType("CoverageDowngrade", BindingFlags.NonPublic)!;
        object none = Activator.CreateInstance(downgrade, new List<Finding>(), null)!;

        _ = typeof(CheckCommand).GetMethod("CollectNotChecked", PrivateStatic)!.Invoke(null, [report, none, plan]);

        List<NotCheckedRule> entries = Read<List<NotCheckedRule>>(report, "NotChecked");
        if (reason is null)
        {
            Assert.Empty(entries);
            return;
        }

        TierFilterAndNoBuildTests.AssertBothNotChecked(entries, reason);
    }

    // CheckCommand.cs:381 and :507: the RUNNING set drives the build and the test run, the SELECTION set does not.
    // The only selected project is a large one with no dll: under a `small` filter nothing runs, so the no-build
    // reuse (:381) refuses nothing and no test is started (:507); with no filter the running set IS the selection
    // and the same project is refused for its missing dll.
    private async Task<(int ExitCode, List<ToolProblem> Problems, List<Finding> Findings)> ExecuteAsync(TestTierFilter? tiers)
    {
        List<TestProject> selection =
        [
            TierFilterAndNoBuildTests.Project("L1.Tests", "large", _repo.Combine("L1.Tests", "bin", "L1.Tests.dll")),
        ];
        object report = NewReport();
        // #1369 S4-2b: the run's sandbox decision sits after the build's working directory; `--no-build` never reads it.
        using TestSandboxDecision sandbox = new(_repo.Path);
        object? task = typeof(CheckCommand).GetMethod("ExecuteSelectedAsync", PrivateStatic)!.Invoke(
            null,
            [
                _repo.Combine("no-such.sln"), null, null, selection, report, _repo.Path, sandbox, _repo.Combine("no-such-dotnet"),
                _repo.Combine("temp"), null, new CheckRunOptions(tiers, NoBuild: true), TestContext.Current.CancellationToken,
            ]);
        int exit = await (Task<int>)task!;
        return (exit, Read<List<ToolProblem>>(report, "Problems"), Read<List<Finding>>(report, "Findings"));
    }

    [Fact]
    public async Task A_partial_filter_runs_and_builds_only_the_running_set_not_the_selectionAsync()
    {
        TestTierFilter small = TierFilterAndNoBuildTests.ParseFilter("small");
        List<TestProject> selection = TierFilterAndNoBuildTests.Selection();
        object plan = Plan(selection, small);
        Assert.Equal(_runningNames, RunningOf(plan).Select(static p => p.Name), StringComparer.Ordinal);
        Assert.NotEqual(selection.Count, RunningOf(plan).Count);

        (int exit, List<ToolProblem> problems, List<Finding> findings) = await ExecuteAsync(small);

        Assert.Empty(problems);
        Assert.Empty(findings);
        Assert.Equal(0, exit);
    }

    [Fact]
    public async Task Without_a_filter_the_running_set_is_the_selection_and_its_missing_dll_is_refusedAsync()
    {
        List<TestProject> selection = TierFilterAndNoBuildTests.Selection();
        Assert.Equal(selection.Select(static p => p.Name), RunningOf(Plan(selection, tiers: null)).Select(static p => p.Name), StringComparer.Ordinal);

        // The docker preflight of the large project resolves the host's docker, judges its ownership (#979) and starts
        // `docker info`. Inside the test sandbox every root-owned path reads as uid 65534 and the host may have no docker,
        // and a small test may not touch the PATH: the row answers the preflight as passed through its seam, and puts the
        // seam back to null when it ends.
        PreflightChecks.DockerProblemSeam = static (_, _) => Task.FromResult<string?>(null);
        int exit;
        List<ToolProblem> problems;
        try
        {
            (exit, problems, _) = await ExecuteAsync(tiers: null);
        }
        finally
        {
            PreflightChecks.DockerProblemSeam = null;
        }

        _ = TierFilterAndNoBuildTests.RefusalProblem(problems, "L1.Tests.dll is missing");
        Assert.NotEqual(0, exit);
    }

    [Fact]
    public async Task A_docker_preflight_problem_is_the_preflight_refusal_of_the_run_and_nothing_is_builtAsync()
    {
        PreflightChecks.DockerProblemSeam = static (_, _) => Task.FromResult<string?>("docker is refused by the row");
        int exit;
        List<ToolProblem> problems;
        try
        {
            (exit, problems, _) = await ExecuteAsync(tiers: null);
        }
        finally
        {
            PreflightChecks.DockerProblemSeam = null;
        }

        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-PREFLIGHT", problem.Id);
        Assert.Equal("docker is refused by the row", problem.Message);
        Assert.Equal(2, exit);
    }
}
