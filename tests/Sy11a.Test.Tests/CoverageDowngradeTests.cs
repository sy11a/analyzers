using System.Reflection;
using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The SYT-COVERAGE downgrade of a filtered run (#1079): a partial tier filter turns the coverage findings into notes
// and carries the note; every tier (or no filter) leaves the findings as they are. Also the rest of the filtered and
// no-build run's seams: the evaluator under an incomplete coverage, the 'Not checked' entries in the written report
// and the wiring of the build step and the running set.
[Collection(ConsoleCollection.Name)]
public sealed class CoverageDowngradeTests
{
    private const string PartialNote = "coverage measured on small, medium only, enforced in the full-tier run";

    private static Finding Make(string ruleId, string level = "error")
        => new(ruleId, level, "m", "src/A.cs", 1, 1, 1, 2, [], []);

    private static TestTierFilter Partial() => new(["small", "medium"]);

    private static TestTierFilter AllTiers() => new(TestTierFilter.ValidTiers);

    private static TestProject Project(string name, string tier)
        => new(name, $"/repo/{name}/{name}.csproj", $"{name}/{name}.csproj", "/x.dll", new TestTierLimit(tier, 1, "1m"));

    // A selection that holds a large project: the small,medium filter leaves it out.
    private static List<TestProject> WithLarge() => [Project("S", "small"), Project("M", "medium"), Project("L", "large")];

    // A selection the small,medium filter leaves nothing out of.
    private static List<TestProject> WithoutLarge() => [Project("S", "small"), Project("M", "medium")];

    [Fact]
    public void The_downgrade_applies_only_when_fewer_projects_ran_than_were_selected()
    {
        Finding[] findings = [Make("SYT-COVERAGE")];

        CheckCommand.CoverageDowngrade excluded = CheckCommand.DowngradeCoverage(findings, Partial(), WithLarge());
        CheckCommand.CoverageDowngrade nothingExcluded = CheckCommand.DowngradeCoverage(findings, Partial(), WithoutLarge());

        Assert.True(TierRunPlan.FilterExcludesProjects(Partial(), WithLarge()));
        Assert.False(TierRunPlan.FilterExcludesProjects(Partial(), WithoutLarge()));
        Assert.Equal(PartialNote, excluded.Note);
        Assert.Equal("note", Assert.Single(excluded.Findings).Level);
        Assert.Null(nothingExcluded.Note);
        Assert.Equal("error", Assert.Single(nothingExcluded.Findings).Level);
    }

    [Fact]
    public void A_filter_that_selects_everything_never_downgrades()
    {
        Finding[] findings = [Make("SYT-COVERAGE")];

        CheckCommand.CoverageDowngrade result = CheckCommand.DowngradeCoverage(findings, AllTiers(), WithLarge());

        Assert.Null(result.Note);
        Assert.Equal("error", Assert.Single(result.Findings).Level);
    }

    [Fact]
    public void A_partial_filter_downgrades_every_coverage_finding_and_carries_the_note()
    {
        Finding[] findings = [Make("SYT-COVERAGE"), Make("SYT-COVERAGE", "warning")];

        CheckCommand.CoverageDowngrade result = CheckCommand.DowngradeCoverage(findings, Partial(), WithLarge());

        Assert.Equal(PartialNote, result.Note);
        Assert.Equal(2, result.Findings.Count);
        Assert.All(result.Findings, static finding => Assert.Equal("note", finding.Level));
        Assert.All(result.Findings, static finding => Assert.Equal("SYT-COVERAGE", finding.RuleId));
    }

    [Fact]
    public void A_filter_naming_every_tier_keeps_the_findings_enforced_without_a_note()
    {
        Finding[] findings = [Make("SYT-COVERAGE")];

        CheckCommand.CoverageDowngrade result = CheckCommand.DowngradeCoverage(findings, AllTiers());

        Assert.Null(result.Note);
        Assert.Equal(findings, result.Findings);
        Assert.Equal("error", Assert.Single(result.Findings).Level);
    }

    [Fact]
    public void No_filter_keeps_the_findings_enforced_without_a_note()
    {
        Finding[] findings = [Make("SYT-COVERAGE")];

        CheckCommand.CoverageDowngrade result = CheckCommand.DowngradeCoverage(findings, filter: null);

        Assert.Null(result.Note);
        Assert.Equal(findings, result.Findings);
        Assert.Equal("error", Assert.Single(result.Findings).Level);
    }

    [Fact]
    public void Every_tier_by_parse_and_no_filter_behave_identically()
    {
        TestTierFilter? parsed = TestTierFilter.TryParse("small,medium,large", out string? error);
        Assert.Null(error);
        Finding[] findings = [Make("SYT-COVERAGE")];

        CheckCommand.CoverageDowngrade viaParse = CheckCommand.DowngradeCoverage(findings, parsed);
        CheckCommand.CoverageDowngrade viaNull = CheckCommand.DowngradeCoverage(findings, filter: null);
        CheckCommand.CoverageDowngrade viaAll = CheckCommand.DowngradeCoverage(findings, AllTiers());

        Assert.Equal(viaNull.Findings, viaParse.Findings);
        Assert.Equal(viaNull.Findings, viaAll.Findings);
        Assert.Null(viaParse.Note);
        Assert.Null(viaAll.Note);
    }

    [Fact]
    public void Empty_findings_produce_no_downgrade_whatever_the_filter()
    {
        foreach (TestTierFilter? filter in new TestTierFilter?[] { null, AllTiers() })
        {
            CheckCommand.CoverageDowngrade result = CheckCommand.DowngradeCoverage([], filter);

            Assert.Empty(result.Findings);
            Assert.Null(result.Note);
        }
    }

    [Fact]
    public void Empty_findings_under_a_partial_filter_have_nothing_to_downgrade()
    {
        CheckCommand.CoverageDowngrade result = CheckCommand.DowngradeCoverage([], Partial());

        Assert.Empty(result.Findings);
    }

    [Fact]
    public void Only_the_coverage_entries_downgrade_among_other_rules_entries()
    {
        Finding other = Make("SYT-COMPLEX");
        Finding coverage = Make("SYT-COVERAGE");
        Finding warned = Make("SYT-TIER", "warning");
        Finding[] findings = [other, coverage, warned];

        CheckCommand.CoverageDowngrade result = CheckCommand.DowngradeCoverage(findings, Partial(), WithLarge());

        Assert.Equal(3, result.Findings.Count);
        Assert.Equal(other, result.Findings[0]);
        Assert.Equal(coverage with { Level = "note" }, result.Findings[1]);
        Assert.Equal(warned, result.Findings[2]);
        Assert.Equal(PartialNote, result.Note);
    }

    // m-d: the evaluator under coverageComplete: false judges nothing; the same input under true is a CRAP finding.
    [Fact]
    public void The_evaluator_judges_nothing_when_the_coverage_is_not_complete_and_judges_when_it_is()
    {
        const string path = "src/A.cs";
        FileCoverage coverage = new(
            new Dictionary<string, Dictionary<int, int>>(StringComparer.Ordinal)
            {
                [path] = new Dictionary<int, int> { [10] = 1, [11] = 1, [12] = 1, [13] = 0 },
            },
            new Dictionary<string, Dictionary<int, BranchCount>>(StringComparer.Ordinal) { [path] = [] });
        FileCoverage none = new(new Dictionary<string, Dictionary<int, int>>(StringComparer.Ordinal));
        MethodRiskInput input = new(new ChangedMethod(path, "N.M()", 9, 10, 13, 28), SmallTested: true, "Lib");

        Assert.Empty(MethodRiskEvaluator.Evaluate([input], coverage, none, coverageComplete: false));
        Assert.Equal("SYT-CRAP", Assert.Single(MethodRiskEvaluator.Evaluate([input], coverage, none, coverageComplete: true)).RuleId);
    }

    // m-d: the 'Not checked' entries reach the written report - the markdown section and the SARIF property.
    [Theory]
    [InlineData(true, null, false, "no build evidence under --no-build")]
    [InlineData(false, "small", true, "measured on small only")]
    public void The_not_checked_entries_reach_the_markdown_section_and_the_sarif_property(bool noBuild, string? tiers, bool excludes, string reasonPiece)
    {
        using TempDirectory repo = new();
        TestTierFilter? filter = tiers is null ? null : new TestTierFilter([tiers]);
        IReadOnlyList<NotCheckedRule> entries = MethodRiskReport.NotChecked(noBuild, filter, excludes);
        Assert.Equal(2, entries.Count);
        string console = FullRuleReportTests.WriteReportCapturingStdout("affected", entries, repo, out string sarifPath);

        ContainsAll(console, "## Not checked", reasonPiece);
        ContainsAll(File.ReadAllText(sarifPath), "sy11a.notChecked", reasonPiece);
    }

    private static void ContainsAll(string text, string heading, string reasonPiece)
    {
        foreach (string piece in new[] { heading, "SYT-CRAP", "SYT-COMPLEX", reasonPiece })
        {
            Assert.True(text.Contains(piece, StringComparison.Ordinal), $"missing '{piece}'");
        }
    }

    // A test project on disk whose dll is newer than its inputs: the reuse lets it through.
    private static TestProject Fresh(TempDirectory repo, string name, string tier)
    {
        DateTime old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        string project = repo.WriteFile($"{name}/{name}.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.SetLastWriteTimeUtc(project, old);
        File.SetLastWriteTimeUtc(repo.WriteFile($"{name}/Code.cs", "class C {}"), old);
        string dll = repo.WriteFile($"{name}/bin/{name}.dll", "x");
        File.SetLastWriteTimeUtc(dll, old.AddDays(200));
        Directory.SetLastWriteTimeUtc(repo.Combine(name), old);
        return new TestProject(name, project, $"{name}/{name}.csproj", dll, new TestTierLimit(tier, 1, "1m"));
    }

    // `CheckCommand.ExecuteSelectedAsync` (private, by reflection) over `projects` in `repo`, with a bogus solution and dotnet
    // and the temp root `repo/temp`, under `sandbox` (#1369 S4-2b: the run's decision sits after the build's working directory)
    // and the given no-build flag: the exit code and the run's tool problems; the SARIF goes to `repo/out.sarif`.
    private static async Task<(int ExitCode, List<ToolProblem> Problems)> ExecuteSelectedAsync(TempDirectory repo, List<TestProject> projects, TestSandboxDecision sandbox, bool noBuild)
    {
        Type reportContext = typeof(CheckCommand).GetNestedType("ReportContext", BindingFlags.NonPublic)!;
        List<ToolProblem> problems = [];
        object report = Activator.CreateInstance(
            reportContext, "affected", null, null, Array.Empty<RunProject>(), new List<Finding>(), problems, repo.Combine("out.sarif"), repo.Path, null)!;
        MethodInfo execute = typeof(CheckCommand).GetMethod("ExecuteSelectedAsync", BindingFlags.NonPublic | BindingFlags.Static)!;

        object? task = execute.Invoke(
            null,
            [
                repo.Combine("no-such.sln"), null, null, projects, report, repo.Path, sandbox, repo.Combine("no-such-dotnet"),
                repo.Combine("temp"), null, new CheckRunOptions(Tiers: null, NoBuild: noBuild), TestContext.Current.CancellationToken,
            ]);
        int exitCode = await (Task<int>)task!;
        return (exitCode, problems);
    }

    // m-e: the wiring. Proves that `CheckCommand.ExecuteSelectedAsync` under `--no-build` takes `BuildSelection.Reuse` and never
    // `BuildSelection.RunAsync`: the dotnet path is bogus (a started build would fail or throw) and the temp root, which a
    // build creates, is never created. The run itself ends without a build problem or a failed-build report.
    [Fact]
    public async Task The_no_build_step_of_the_check_reuses_the_tree_and_starts_no_buildAsync()
    {
        using TempDirectory repo = new();
        TestProject fresh = Fresh(repo, "Quiet.Tests", "small");
        using TestSandboxDecision sandbox = new(repo.Path);

        (_, List<ToolProblem> problems) = await ExecuteSelectedAsync(repo, [fresh], sandbox, noBuild: true);

        Assert.False(Directory.Exists(repo.Combine("temp")));
        Assert.DoesNotContain(problems, static problem => problem.Id is "SY-BUILD" or "SY-BUILDLOG");
    }

    // #1369 S4-2b row 11: a build the build sandbox refuses (the run's decision refused, TestSandboxDecision's seam) is one
    // SYT-PREFLIGHT problem with the build step's prefix and the decision's text, exit 2, no SY-BUILD, and the report carries no
    // build duration; no build started (the dotnet is bogus, and nothing but the temp root's build folder was created).
    // Vacuity: on 9033bcc4f ExecuteSelectedAsync has no sandbox parameter (the reflected call fails on its count), the seam's
    // decision was never read by the build, and the bogus dotnet failed the build as SY-BUILD.
    [Fact]
    public async Task A_build_the_build_sandbox_refuses_is_one_syt_preflight_problem_with_no_build_durationAsync()
    {
        using TempDirectory repo = new();
        using TestSandboxDecision sandbox = new(repo.Path, new ToolSandboxDecision(BubblewrapPath: null, Network: null, "the fixture's decision is refused"), packages: null);

        (int exitCode, List<ToolProblem> problems) = await ExecuteSelectedAsync(repo, [], sandbox, noBuild: false);

        ToolProblem problem = Assert.Single(problems);
        Assert.Equal((2, "SYT-PREFLIGHT", "the build sandbox cannot run the build: the fixture's decision is refused"), (exitCode, problem.Id, problem.Message));
        Assert.DoesNotContain("sy11a.buildSeconds", await File.ReadAllTextAsync(repo.Combine("out.sarif"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(repo.Combine("temp", "build")));
    }

    // m-e: the projects the run takes under a filter are the filter's, not the whole selection: the large project
    // has no dll, and only the whole selection is refused for it.
    [Fact]
    public void The_projects_the_run_takes_under_a_filter_are_the_filters_and_the_reuse_of_them_ignores_the_rest()
    {
        using TempDirectory repo = new();
        MethodInfo running = typeof(TierRunPlan).GetMethod("RunningProjects", BindingFlags.NonPublic | BindingFlags.Static)!;
        TestProject small = Fresh(repo, "S.Tests", "small");
        TestProject large = Project("L.Tests", "large") with { TargetPath = repo.Combine("L.Tests", "bin", "L.Tests.dll") };
        List<TestProject> selection = [small, large];

        List<TestProject> taken = (List<TestProject>)running.Invoke(null, [selection, Partial()])!;

        Assert.Equal(["S.Tests"], taken.Select(static project => project.Name), StringComparer.Ordinal);
        Assert.Empty(BuildSelection.Reuse(taken, repo.Path).EvidenceProblems);
        Assert.NotEmpty(BuildSelection.Reuse(selection, repo.Path).EvidenceProblems);
    }
}
