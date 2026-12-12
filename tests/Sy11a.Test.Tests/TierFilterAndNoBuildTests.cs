using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// `check --tiers` and `check --no-build` (#1079), on the pieces the real run is made of: the filter parse, the tier
// note, the no-build reuse of the build step, the missing-compiler-inputs problem, and the usage refusal of the root.
[Collection(ConsoleCollection.Name)]
public sealed class TierFilterAndNoBuildTests : IDisposable
{
    private static readonly string[] _smallAndMedium = ["small", "medium"];
    private static readonly string[] _runningNames = ["S1.Tests", "S2.Tests", "M1.Tests"];

    private readonly TempDirectory _repo = new();

    public void Dispose() => _repo.Dispose();

    internal static TestProject Project(string name, string tier, string targetPath = "/x.dll")
        => new(name, $"/repo/tests/{name}/{name}.csproj", $"tests/{name}/{name}.csproj", targetPath, new TestTierLimit(tier, 1, "1m"));

    internal static List<TestProject> Selection()
    {
        return
        [
            Project("S1.Tests", "small"),
            Project("S2.Tests", "small"),
            Project("M1.Tests", "medium"),
            Project("L1.Tests", "large"),
        ];
    }

    internal static TestTierFilter ParseFilter(string value)
    {
        TestTierFilter? filter = TestTierFilter.TryParse(value, out string? error);
        Assert.Null(error);
        return Assert.IsType<TestTierFilter>(filter);
    }

    // The single SYT-RUN problem a no-build refusal produces: one problem, the SYT-RUN id, a message that names each
    // given piece and carries the rebuild hint. Returns the problem so a case can assert on the message further.
    internal static ToolProblem RefusalProblem(IReadOnlyList<ToolProblem> problems, params string[] messagePieces)
    {
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        foreach (string piece in messagePieces)
        {
            Assert.Contains(piece, problem.Message, StringComparison.Ordinal);
        }

        Assert.Contains("rebuild", problem.Message, StringComparison.Ordinal);
        return problem;
    }

    // 1. Tier filtering: only the listed tiers' projects run; the report names the tiers that ran and the skipped count.

    [Fact]
    public void A_partial_list_keeps_only_the_named_tiers_in_tier_order()
    {
        TestTierFilter filter = ParseFilter(" medium , small ");

        Assert.Equal(_smallAndMedium, filter.Tiers, StringComparer.Ordinal);
        Assert.Equal("small, medium", filter.Names);
        Assert.True(filter.Runs("small"));
        Assert.True(filter.Runs("medium"));
        Assert.False(filter.Runs("large"));
        List<string> running = [.. Selection().Where(project => filter.Runs(project.Tier.Tier)).Select(static project => project.Name)];
        Assert.Equal(_runningNames, running, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("small", "- ran: small (2 project(s))", "- skipped: medium (1 project(s)), large (1 project(s))")]
    [InlineData("small,large", "- ran: small (2 project(s)), large (1 project(s))", "- skipped: medium (1 project(s))")]
    public void The_tier_note_names_the_tiers_that_ran_and_the_skipped_ones(string value, string ran, string skipped)
    {
        string note = TierRunReport.Build(ParseFilter(value), Selection());

        Assert.Contains("## Test tiers (report only)", note, StringComparison.Ordinal);
        Assert.Contains(ran, note, StringComparison.Ordinal);
        Assert.Contains(skipped, note, StringComparison.Ordinal);
    }

    [Fact]
    public void The_tier_note_counts_a_skipped_tier_with_no_selected_project_as_zero()
    {
        string note = TierRunReport.Build(ParseFilter("small"), [Project("S1.Tests", "small"), Project("M1.Tests", "medium")]);

        Assert.Contains("- skipped: medium (1 project(s)), large (0 project(s))", note, StringComparison.Ordinal);
    }

    // The running set the run computes (`RunningProjects`): with a filter that leaves a project out, fewer projects run
    // than were selected and the report counts exactly the ran tiers' projects; with no exclusion, all selected ran.
    [Fact]
    public void The_running_set_leaves_out_the_excluded_projects_and_keeps_every_selected_one_without_exclusion()
    {
        List<TestProject> selection = Selection();
        TestTierFilter smallOnly = ParseFilter("small");

        Assert.True(TierRunPlan.FilterExcludesProjects(smallOnly, selection));
        string note = TierRunReport.Build(smallOnly, selection);
        Assert.Contains("- ran: small (2 project(s))", note, StringComparison.Ordinal);
        Assert.Contains("large (1 project(s))", note.Split("- skipped:")[1], StringComparison.Ordinal);

        Assert.False(TierRunPlan.FilterExcludesProjects(smallOnly, [Project("S1.Tests", "small"), Project("S2.Tests", "small")]));
        Assert.False(TierRunPlan.FilterExcludesProjects(new TestTierFilter(TestTierFilter.ValidTiers), selection));
    }

    // 3. Under all tiers (the default and the all-tiers list) the run is the run without the flag.

    [Theory]
    [InlineData(null)]
    [InlineData("small,medium,large")]
    [InlineData("large, medium,small")]
    [InlineData("small,medium,large,small")]
    public void No_flag_and_a_list_naming_every_tier_is_no_filter(string? value)
    {
        TestTierFilter? filter = TestTierFilter.TryParse(value, out string? error);

        Assert.Null(filter);
        Assert.Null(error);
    }

    [Fact]
    public void The_default_options_run_every_tier_and_build()
    {
        Assert.Null(CheckRunOptions.Default.Tiers);
        Assert.False(CheckRunOptions.Default.NoBuild);
    }

    // 4. Unknown tier names: usage refusal naming the valid tiers.

    [Theory]
    [InlineData("tiny")]
    [InlineData("small,huge")]
    [InlineData("Small")]
    [InlineData("small;medium")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" , ")]
    [InlineData(",")]
    public void An_unknown_or_empty_or_blank_list_is_a_usage_refusal_naming_the_valid_tiers(string value)
    {
        TestTierFilter? filter = TestTierFilter.TryParse(value, out string? error);

        Assert.Null(filter);
        Assert.NotNull(error);
        Assert.Contains("(small, medium, large)", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task The_root_exits_2_on_an_empty_or_blank_tiers_value_and_names_the_valid_tiersAsync(string value)
    {
        (int exitCode, string stderr) = await StderrCapture.RunAsync(
            async () => await CliRoot.Build().Parse(["check", "--tiers", value]).InvokeAsync(configuration: null, TestContext.Current.CancellationToken));

        Assert.Equal(2, exitCode);
        Assert.Contains("(small, medium, large)", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void The_refusal_names_the_offending_tier()
    {
        _ = TestTierFilter.TryParse("small,huge", out string? error);

        Assert.Contains("'huge'", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("check", "--tiers", "huge")]
    [InlineData("check", "--tiers", "small,nope", "--no-build")]
    public async Task The_root_exits_2_on_an_unknown_tier_and_names_the_valid_tiers_without_runningAsync(params string[] args)
    {
        string offending = args[2].Contains("nope", StringComparison.Ordinal) ? "nope" : "huge";
        (int exitCode, string stderr) = await StderrCapture.RunAsync(
            async () => await CliRoot.Build().Parse(args).InvokeAsync(configuration: null, TestContext.Current.CancellationToken));

        Assert.Equal(2, exitCode);
        Assert.Equal(
            "sy11a-test: --tiers must name test tiers (small, medium, large); got '" + offending + "'" + Environment.NewLine,
            stderr);
    }

    // 5. --no-build: the build is skipped when the inputs exist; a missing input is a SYT-RUN problem naming it.

    [Fact]
    public void No_build_with_every_assembly_on_disk_reports_no_problem_and_no_build()
    {
        List<TestProject> selection = [OnDisk("A.Tests", inputs: _old, dll: _new), OnDisk("B.Tests", inputs: _old, dll: _new)];

        BuildSelectionResult result = BuildSelection.Reuse(selection, _repo.Path);

        Assert.Null(result.FailedBuild);
        Assert.Empty(result.EvidenceProblems);
        Assert.Equal(0, result.Seconds);
        Assert.Null(result.OtherConfigurations);
    }

    [Fact]
    public void No_build_with_a_missing_assembly_is_a_SYT_RUN_problem_naming_what_to_rebuild()
    {
        TestProject present = OnDisk("A.Tests", inputs: _old, dll: _new);
        string missing = _repo.Combine("b", "B.Tests.dll");

        BuildSelectionResult result = BuildSelection.Reuse([present, Project("B.Tests", "small", missing)], _repo.Path);

        ToolProblem problem = RefusalProblem(result.EvidenceProblems, "b/B.Tests.dll is missing");
        Assert.DoesNotContain("A.Tests.dll", problem.Message, StringComparison.Ordinal);
        Assert.Null(result.FailedBuild);
        Assert.False(File.Exists(missing));
    }

    [Fact]
    public void No_build_names_every_missing_assembly_and_leaves_the_evidence_empty()
    {
        List<TestProject> selection =
        [
            Project("A.Tests", "small", _repo.Combine("a", "A.Tests.dll")),
            Project("B.Tests", "large", _repo.Combine("b", "B.Tests.dll")),
        ];

        BuildSelectionResult result = BuildSelection.Reuse(selection, _repo.Path);

        Assert.Equal(2, result.EvidenceProblems.Count);
        Assert.All(result.EvidenceProblems, static problem => Assert.Equal("SYT-RUN", problem.Id));
        Assert.Contains("a/A.Tests.dll", result.EvidenceProblems[0].Message, StringComparison.Ordinal);
        Assert.Contains("b/B.Tests.dll", result.EvidenceProblems[1].Message, StringComparison.Ordinal);
        Assert.Same(CscEvidenceIndex.Empty, result.Evidence);
    }

    // 2. The stale-dll refusal: the dll is compared with the newest input of the project and of a referenced project.

    private static readonly DateTime _old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _new = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    private static string Touch(string path, DateTime utc)
    {
        File.SetLastWriteTimeUtc(path, utc);
        return path;
    }

    // A test project on disk: the project file, one source, the dll; every input at `inputs`, the dll at `dll`.
    // `extra` is further project XML (an `<Import>`); the walked directory's own write time is part of the walk, so the
    // directory is set to `inputs` too.
    private TestProject OnDisk(string name, DateTime inputs, DateTime dll, string? reference = null, string extra = "")
    {
        string refItem = reference is null ? string.Empty : $"<ItemGroup><ProjectReference Include=\"{reference}\" /></ItemGroup>";
        string project = _repo.WriteFile($"{name}/{name}.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\">{extra}{refItem}</Project>");
        _ = Touch(project, inputs);
        _ = Touch(_repo.WriteFile($"{name}/Code.cs", "class C {}"), inputs);
        string target = Touch(_repo.WriteFile($"{name}/bin/{name}.dll", "x"), dll);
        Directory.SetLastWriteTimeUtc(_repo.Combine(name), inputs);
        return new TestProject(name, project, $"{name}/{name}.csproj", target, new TestTierLimit("small", 1, "1m"));
    }

    [Fact]
    public void A_dll_older_than_the_newest_input_is_a_SYT_RUN_problem_naming_the_project()
    {
        TestProject stale = OnDisk("Stale.Tests", inputs: _new, dll: _old);

        BuildSelectionResult result = BuildSelection.Reuse([stale], _repo.Path);

        _ = RefusalProblem(result.EvidenceProblems, "Stale.Tests", "Stale.Tests/Stale.Tests.csproj");
        Assert.Null(result.FailedBuild);
    }

    [Fact]
    public void A_dll_older_than_a_changed_source_alone_is_refused()
    {
        TestProject project = OnDisk("Src.Tests", inputs: _old, dll: _new);
        _ = Touch(_repo.Combine("Src.Tests", "Code.cs"), _new.AddDays(1));

        BuildSelectionResult result = BuildSelection.Reuse([project], _repo.Path);

        _ = RefusalProblem(result.EvidenceProblems, "Src.Tests");
    }

    [Fact]
    public void A_dll_newer_than_every_input_is_not_refused()
    {
        TestProject fresh = OnDisk("Fresh.Tests", inputs: _old, dll: _new);

        BuildSelectionResult result = BuildSelection.Reuse([fresh], _repo.Path);

        Assert.Empty(result.EvidenceProblems);
        Assert.Null(result.FailedBuild);
    }

    // Ref.Tests (inputs old) references Lib; the two dll times and the reference text are the differing values.
    private BuildSelectionResult ReuseReferencing(DateTime libInputs, DateTime libDll, DateTime testsDll, string reference)
    {
        _ = OnDisk("Lib", inputs: libInputs, dll: libDll);
        TestProject tests = OnDisk("Ref.Tests", inputs: _old, dll: testsDll, reference: reference);

        return BuildSelection.Reuse([tests], _repo.Path);
    }

    // The tests project is the head of a chain: each (name, inputs, dll) entry references the next one.
    private BuildSelectionResult ReuseChain(params (string Name, DateTime Inputs, DateTime Dll)[] chain)
    {
        TestProject? head = null;
        for (int i = chain.Length - 1; i >= 0; i--)
        {
            head = OnDisk(chain[i].Name, chain[i].Inputs, chain[i].Dll, i + 1 < chain.Length ? $"../{chain[i + 1].Name}/{chain[i + 1].Name}.csproj" : null);
        }

        return BuildSelection.Reuse([head!], _repo.Path);
    }

    // A directory file (or global.json) above the project directory, written at the given time.
    private IReadOnlyList<ToolProblem> ReuseWithFileAbove(string projectName, string fileName, string content, DateTime fileTime)
    {
        TestProject tests = OnDisk(projectName, inputs: _old, dll: _new);
        _ = Touch(_repo.WriteFile(fileName, content), fileTime);

        return BuildSelection.Reuse([tests], _repo.Path).EvidenceProblems;
    }

    [Fact]
    public void A_dll_older_than_a_referenced_projects_input_is_refused_naming_the_test_project()
    {
        BuildSelectionResult result = ReuseReferencing(_new, _new, _new.AddDays(-30), "../Lib/Lib.csproj");

        _ = RefusalProblem(result.EvidenceProblems, "Ref.Tests");
    }

    [Fact]
    public void A_stale_referenced_dll_is_refused_naming_the_referenced_assembly_and_the_test_project()
    {
        BuildSelectionResult result = ReuseReferencing(_new, _old, _new.AddDays(1), "../Lib/Lib.csproj");

        ToolProblem problem = RefusalProblem(result.EvidenceProblems, "Lib");
        Assert.Contains("is older than its inputs; rebuild before running with --no-build (referenced by Ref.Tests)", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dll_newer_than_a_referenced_projects_inputs_is_not_refused()
    {
        _ = OnDisk("Lib", inputs: _old, dll: _old);
        TestProject tests = OnDisk("Ref.Tests", inputs: _old, dll: _new, reference: "../Lib/Lib.csproj");

        BuildSelectionResult result = BuildSelection.Reuse([tests], _repo.Path);

        Assert.Empty(result.EvidenceProblems);
    }

    // 5. --no-build never builds: the reuse touches nothing on disk, takes no build time and starts no build.

    [Fact]
    public void No_build_leaves_the_tree_untouched_and_starts_no_build()
    {
        TestProject fresh = OnDisk("Quiet.Tests", inputs: _old, dll: _new);
        string[] before = Directory.GetFileSystemEntries(_repo.Path, "*", SearchOption.AllDirectories);
        Array.Sort(before, StringComparer.Ordinal);

        BuildSelectionResult result = BuildSelection.Reuse([fresh], _repo.Path);

        string[] after = Directory.GetFileSystemEntries(_repo.Path, "*", SearchOption.AllDirectories);
        Array.Sort(after, StringComparer.Ordinal);
        Assert.Equal(before, after);
        Assert.Equal(0, result.Seconds);
        Assert.Null(result.FailedBuild);
        Assert.Null(result.OtherConfigurations);
        Assert.Same(CscEvidenceIndex.Empty, result.Evidence);
    }

    // 1. The 'Not checked' entries of the two risk rules.

    internal const string NoBuildReason = "no build evidence under --no-build; the full affected run checks them";

    [Fact]
    public void Under_no_build_both_rules_are_not_checked_with_the_exact_reason()
        => AssertBothNotChecked(MethodRiskReport.NotChecked(noBuild: true, tiers: null, tierFilterExcludesProjects: false), NoBuildReason);

    internal static void AssertBothNotChecked(IReadOnlyList<NotCheckedRule> entries, string reason)
    {
        Assert.Equal("SYT-CRAP", entries[0].RuleId);
        Assert.Equal("SYT-COMPLEX", entries[1].RuleId);
        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry => Assert.Equal(reason, entry.Reason));
    }

    [Fact]
    public void Under_a_filter_that_excluded_a_project_both_rules_are_not_checked_with_the_exact_reason()
    {
        TestTierFilter filter = ParseFilter("small,medium");
        List<TestProject> selection = [Project("S1.Tests", "small"), Project("L1.Tests", "large")];

        AssertBothNotChecked(
            MethodRiskReport.NotChecked(noBuild: false, filter, TierRunPlan.FilterExcludesProjects(filter, selection)),
            "measured on small, medium only; the full-tier run checks them");
    }

    [Fact]
    public void A_partial_list_that_excluded_nothing_is_fully_checked()
    {
        TestTierFilter filter = ParseFilter("small,medium");
        List<TestProject> selection = [Project("S1.Tests", "small"), Project("M1.Tests", "medium")];

        bool excludes = TierRunPlan.FilterExcludesProjects(filter, selection);

        Assert.False(excludes);
        Assert.Empty(MethodRiskReport.NotChecked(noBuild: false, filter, excludes));
    }

    [Fact]
    public void No_build_wins_over_a_partial_filter()
    {
        IReadOnlyList<NotCheckedRule> entries = MethodRiskReport.NotChecked(noBuild: true, ParseFilter("small"), tierFilterExcludesProjects: true);

        Assert.All(entries, static entry => Assert.Equal(NoBuildReason, entry.Reason));
    }

    [Fact]
    public void A_built_all_tiers_run_has_no_not_checked_entry()
    {
        Assert.Empty(MethodRiskReport.NotChecked(noBuild: false, tiers: null, tierFilterExcludesProjects: false));
        Assert.Empty(MethodRiskReport.NotChecked(noBuild: false, new TestTierFilter(TestTierFilter.ValidTiers), tierFilterExcludesProjects: false));
    }

    // One changed project with no compiler evidence, evaluated under the given build mode.
    private (List<ToolProblem> Problems, List<Finding> Findings) EvaluateWithoutEvidence(
        bool noBuild, TestTierFilter? tiers = null, bool tierFilterExcludesProjects = false)
    {
        string project = _repo.Combine("src", "A", "A.csproj");
        ChangedLines changed = new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal)
        {
            ["src/A/A.cs"] = new(WholeFile: true, []),
        }, NoRepositoryRoot.Value);
        TestChangeAnalysis changes = new([], new HashSet<string>(StringComparer.Ordinal), changed, ["src/A/A.csproj"]);
        AffectedRunInputs inputs = new(
            changes, [], new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>([project], StringComparer.Ordinal), new HashSet<string>([project], StringComparer.Ordinal));
        List<ToolProblem> problems = [];
        List<Finding> findings = [];

        MethodRiskReport.Evaluate(inputs, [], CscEvidenceIndex.Empty, _repo.Path, findings, problems, TestContext.Current.CancellationToken, noBuild, tiers, tierFilterExcludesProjects);

        return (problems, findings);
    }

    [Fact]
    public void No_build_without_the_compiler_inputs_is_not_checked_and_never_a_problem_or_a_finding()
    {
        (List<ToolProblem> problems, List<Finding> findings) = EvaluateWithoutEvidence(noBuild: true);

        Assert.Empty(problems);
        Assert.Empty(findings);
    }

    [Fact]
    public void A_built_run_with_missing_compiler_inputs_is_still_a_problem()
    {
        (List<ToolProblem> problems, _) = EvaluateWithoutEvidence(noBuild: false);

        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.Contains("src/A/A.csproj", problem.Message, StringComparison.Ordinal);
    }

    // m-d: a partial filter that left a project out checks nothing of the two rules either: no problem, no finding.
    [Fact]
    public void A_partial_filter_that_excluded_a_project_without_the_compiler_inputs_is_not_a_problem_or_a_finding()
    {
        (List<ToolProblem> problems, List<Finding> findings) = EvaluateWithoutEvidence(noBuild: false, ParseFilter("small"), tierFilterExcludesProjects: true);

        Assert.Empty(problems);
        Assert.Empty(findings);
    }

    // The staleness walk: the backslash, the cycle, the inputs above the project, an import, two hops, the unresolvable.

    [Fact]
    public void A_backslash_in_a_project_reference_resolves_and_the_stale_referenced_dll_is_refused()
    {
        BuildSelectionResult result = ReuseReferencing(_new, _old, _new.AddDays(1), @"..\Lib\Lib.csproj");

        ToolProblem problem = RefusalProblem(result.EvidenceProblems, "Lib/Lib.csproj");
        Assert.Contains("(referenced by Ref.Tests)", problem.Message, StringComparison.Ordinal);
    }

    // n-2: the imported file's mtime alone decides. A backslash that did not resolve would be "cannot be resolved" for
    // both rows (a refusal for the old one, a refusal where the fresh one passes), so the newer file must be refused as
    // STALE (not as unresolved) and the older one must pass.
    [Theory]
    [InlineData(2, true)]
    [InlineData(-400, false)]
    public void A_backslash_in_an_import_resolves_and_the_imported_files_mtime_decides(int importedDaysAfterDll, bool stale)
    {
        _ = Touch(_repo.WriteFile("shared/x.props", "<Project />"), _new.AddDays(importedDaysAfterDll));
        TestProject tests = OnDisk("Imp.Tests", inputs: _old, dll: _new, extra: "<Import Project=\"..\\shared\\x.props\" />");

        BuildSelectionResult result = BuildSelection.Reuse([tests], _repo.Path);

        if (!stale)
        {
            Assert.Empty(result.EvidenceProblems);
            return;
        }

        ToolProblem problem = RefusalProblem(result.EvidenceProblems, "Imp.Tests", "is older than its inputs");
        Assert.DoesNotContain("cannot be resolved", problem.Message, StringComparison.Ordinal);
    }

    // m-b / m-2: a deleted input is seen through the directory that held it: deleting the source (the directory's own
    // write time moves to now, later than the dll) refuses the dll as stale; the same tree without the deletion passes.
    [Fact]
    public void A_deleted_source_file_makes_the_dll_stale_through_the_directory_it_was_in()
    {
        TestProject tests = OnDisk("Del.Tests", inputs: _old, dll: _new);
        Assert.Empty(BuildSelection.Reuse([tests], _repo.Path).EvidenceProblems);

        File.Delete(_repo.Combine("Del.Tests", "Code.cs"));

        _ = RefusalProblem(BuildSelection.Reuse([tests], _repo.Path).EvidenceProblems, "Del.Tests", "is older than its inputs");
    }


    // A walk that never ends hangs the row (the test run's own timeout stops it): the row returns only when the walk ends.
    // The cycle rows go through it by name so the intent reads at the call.
    private static BuildSelectionResult ReuseWithin(IReadOnlyList<TestProject> projects, string root)
        => BuildSelection.Reuse(projects, root);

    [Fact]
    public void Two_projects_that_reference_each_other_end_the_walk_and_a_fresh_pair_is_not_refused()
    {
        _ = OnDisk("B", inputs: _old, dll: _new, reference: "../A/A.csproj");
        TestProject a = OnDisk("A", inputs: _old, dll: _new, reference: "../B/B.csproj");

        BuildSelectionResult result = ReuseWithin([a], _repo.Path);

        Assert.Empty(result.EvidenceProblems);
    }

    [Fact]
    public void Two_projects_that_reference_each_other_end_the_walk_and_a_stale_one_of_them_is_refused_once()
    {
        _ = OnDisk("B", inputs: _new, dll: _old, reference: "../A/A.csproj");
        TestProject a = OnDisk("A", inputs: _old, dll: _new.AddDays(1), reference: "../B/B.csproj");

        BuildSelectionResult result = ReuseWithin([a], _repo.Path);

        ToolProblem problem = RefusalProblem(result.EvidenceProblems, "B/B.csproj", "referenced by A");
        Assert.Contains("is older than its inputs", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_project_that_references_itself_ends_the_walk()
    {
        TestProject self = OnDisk("Self", inputs: _old, dll: _new, reference: "Self.csproj");

        BuildSelectionResult result = ReuseWithin([self], _repo.Path);

        Assert.Empty(result.EvidenceProblems);
    }

    // m-f: the inputs above the project directory are compared.
    [Theory]
    [InlineData("Directory.Build.props")]
    [InlineData("Directory.Build.targets")]
    [InlineData("Directory.Packages.props")]
    public void A_newer_directory_file_above_the_project_directory_makes_the_dll_stale(string fileName)
        => _ = RefusalProblem(ReuseWithFileAbove("Above.Tests", fileName, "<Project />", _new.AddDays(1)), "Above.Tests");

    [Fact]
    public void An_older_directory_file_above_the_project_directory_does_not_make_the_dll_stale()
        => Assert.Empty(ReuseWithFileAbove("Above.Tests", "Directory.Build.props", "<Project />", _old));

    [Fact]
    public void A_newer_global_json_makes_the_dll_stale()
        => _ = RefusalProblem(ReuseWithFileAbove("Sdk.Tests", "global.json", "{}", _new.AddDays(1)), "Sdk.Tests");

    [Fact]
    public void A_newer_explicit_import_makes_the_dll_stale_and_an_older_one_does_not()
    {
        _ = Touch(_repo.WriteFile("shared/new.props", "<Project />"), _new.AddDays(1));
        _ = Touch(_repo.WriteFile("shared/old.props", "<Project />"), _old);
        TestProject stale = OnDisk("Stale.Tests", inputs: _old, dll: _new, extra: "<Import Project=\"../shared/new.props\" />");
        TestProject fresh = OnDisk("Fresh.Tests", inputs: _old, dll: _new, extra: "<Import Project=\"../shared/old.props\" />");

        BuildSelectionResult result = BuildSelection.Reuse([stale, fresh], _repo.Path);

        _ = RefusalProblem(result.EvidenceProblems, "Stale.Tests");
    }

    // m-f: a two-hop reference A -> B -> C is compared as far as C.
    [Fact]
    public void A_newer_input_of_a_project_two_hops_away_makes_the_test_dll_stale()
    {
        BuildSelectionResult result = ReuseChain(
            ("A.Tests", _old, _new), ("B", _old, _new.AddDays(2)), ("C", _new.AddDays(1), _new.AddDays(2)));

        _ = RefusalProblem(result.EvidenceProblems, "A.Tests");
    }

    [Fact]
    public void A_stale_dll_of_a_project_two_hops_away_is_refused_naming_it()
    {
        BuildSelectionResult result = ReuseChain(
            ("A.Tests", _old, _new.AddDays(3)), ("B", _old, _new.AddDays(2)), ("C", _new, _old));

        ToolProblem problem = RefusalProblem(result.EvidenceProblems, "C/C.csproj", "referenced by A.Tests");
        Assert.Contains("is older than its inputs", problem.Message, StringComparison.Ordinal);
    }

    // #1079: a referenced project with no dll under bin matching its file name is a skipped edge: the run still succeeds
    // (no problem) and one report-only SYT-RUN-ADVISORY names the edge.
    // Ref.Tests referencing Lib; when skipEdge, Lib's dll no longer matches its project file name.
    private (BuildSelectionResult Result, List<AdvisorySignal> Advisories) ReuseOverLib(bool skipEdge)
    {
        _ = OnDisk("Lib", inputs: _old, dll: _old);
        if (skipEdge)
        {
            File.Move(_repo.Combine("Lib", "bin", "Lib.dll"), _repo.Combine("Lib", "bin", "Other.dll"));
        }

        TestProject tests = OnDisk("Ref.Tests", inputs: _old, dll: _new, reference: "../Lib/Lib.csproj");
        List<AdvisorySignal> collected = [];

        return (BuildSelection.Reuse([tests], _repo.Path, collected), collected);
    }

    [Fact]
    public void A_skipped_walk_edge_is_no_problem_and_one_advisory_names_it()
    {
        (BuildSelectionResult result, List<AdvisorySignal> advisories) = ReuseOverLib(skipEdge: true);

        Assert.Empty(result.EvidenceProblems);
        Assert.Null(result.FailedBuild);
        AdvisorySignal only = Assert.Single(advisories);
        Assert.Equal("SYT-RUN-ADVISORY", only.Kind);
        foreach (string piece in new[] { "Lib/Lib.csproj", "no dll under bin matching the project file name", "report only" })
        {
            Assert.Contains(piece, only.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_walk_without_a_skipped_edge_adds_no_advisory()
    {
        (BuildSelectionResult result, List<AdvisorySignal> advisories) = ReuseOverLib(skipEdge: false);

        Assert.Empty(result.EvidenceProblems);
        Assert.Empty(advisories);
    }

    // m-4: a ProjectReference declared in a Directory.Build.props is not followed; the run still succeeds (no problem)
    // and the report-only advisory names the skipped edge.
    [Fact]
    public void A_project_reference_in_a_Directory_Build_props_is_no_problem_and_the_advisory_names_the_skipped_edge()
    {
        _ = Touch(
            _repo.WriteFile("Directory.Build.props", "<Project><ItemGroup><ProjectReference Include=\"../Lib/Lib.csproj\" /></ItemGroup></Project>"),
            _old);
        TestProject tests = OnDisk("Props.Tests", inputs: _old, dll: _new);
        List<AdvisorySignal> advisories = [];

        BuildSelectionResult result = BuildSelection.Reuse([tests], _repo.Path, advisories);

        Assert.Empty(result.EvidenceProblems);
        Assert.Null(result.FailedBuild);
        AdvisorySignal only = Assert.Single(advisories);
        Assert.Equal("SYT-RUN-ADVISORY", only.Kind);
        Assert.Equal(
            "the staleness walk of --no-build skipped 1 comparison edge (report only): "
            + "the ProjectReference of an imported file is not followed: Directory.Build.props (../Lib/Lib.csproj); "
            + "the assembly behind it was not compared for staleness",
            only.Message);
    }

    // #1079: a deleted or unreadable input names the input and says a rebuild cannot fix it.
    [Fact]
    public void A_deleted_input_refusal_names_it_and_says_a_rebuild_cannot_fix_it()
    {
        TestProject tests = OnDisk("Gone.Tests", inputs: _old, dll: _new, reference: "../Missing/Missing.csproj");

        BuildSelectionResult result = BuildSelection.Reuse([tests], _repo.Path);

        ToolProblem problem = RefusalProblem(result.EvidenceProblems, "Missing/Missing.csproj", "it does not exist");
        Assert.Contains("a rebuild cannot fix this: restore it", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("rebuild before running", problem.Message, StringComparison.Ordinal);
    }

    // The unresolvable reference fails closed and the refusal names it.
    [Theory]
    [InlineData("Gone.Tests", "../Missing/Missing.csproj", "", "Missing/Missing.csproj", "Gone.Tests/Gone.Tests.csproj")]
    [InlineData("Prop.Tests", "$(Root)/Lib/Lib.csproj", "", "$(Root)/Lib/Lib.csproj", null)]
    [InlineData("Imp.Tests", null, "<Import Project=\"../shared/gone.props\" />", "shared/gone.props", null)]
    public void An_unresolvable_reference_or_import_is_refused_naming_it(
        string name, string? reference, string extra, string named, string? alsoNamed)
    {
        TestProject tests = OnDisk(name, inputs: _old, dll: _new, reference: reference, extra: extra);

        BuildSelectionResult result = BuildSelection.Reuse([tests], _repo.Path);

        string[] pieces = alsoNamed is null ? [named, "cannot be resolved"] : [named, "cannot be resolved", alsoNamed];
        _ = RefusalProblem(result.EvidenceProblems, pieces);
    }

}
