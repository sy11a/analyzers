using Sy11a.Gate;
using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.GateSignalsRuleTestSupport;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0106, a stricter gate not typed feat (0010 R-052, R-012): the catalog and globalconfig signals, the message, the skips,
/// the bot branch that R-012 does not exempt here and the catalog the gate cannot read. The last tests build the plan's case
/// from catalog and globalconfig snippets of this repository's format: rule-adding diffs typed feat pass, typed fix they fire.
/// </summary>
public sealed class GateSignalsRuleTests
{
    private static readonly string[] _catalogPath = [Catalog];

    private static readonly string[] _globalConfigPath = [GlobalConfig];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The run over a change of the catalog alone, from baseText to headText (null: the catalog is deleted).
    private static RunContext CatalogContext(string title, string baseText, string? headText, string branch = "feature/x")
    {
        return Context(
            title,
            _catalogPath,
            Files(Catalog, baseText, headText),
            branch: branch,
            deleted: headText is null ? _catalogPath : null);
    }

    // The run over a change of the globalconfig alone, from baseText to headText (null: the globalconfig is deleted).
    private static RunContext ConfigContext(string title, string? baseText, string? headText)
    {
        return Context(
            title,
            _globalConfigPath,
            Files(GlobalConfig, baseText, headText),
            deleted: headText is null ? _globalConfigPath : null);
    }

    // One finding whose message names every one of the ids as added.
    private static void AssertAddsEach(RuleOutcome outcome, params string[] ids)
    {
        string message = OneMessage(outcome);
        foreach (string id in ids)
        {
            Assert.Contains("adds " + id, message, StringComparison.Ordinal);
        }
    }

    private static string OneMessage(RuleOutcome outcome) => Assert.Single(outcome.Findings).Message;

    [Fact]
    public void The_rule_is_SYG0106_and_needs_the_text_and_the_diff()
    {
        GateSignalsRule rule = new();

        Assert.Equal("SYG0106", rule.Info.Id);
        Assert.Equal(RuleInputs.PullRequestText | RuleInputs.Diff, rule.Needs);
    }

    [Fact]
    public async Task A_fix_that_adds_a_rule_id_is_one_finding_that_names_it_and_proposes_featAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(CatalogContext("fix: add a rule", CatalogOf("CA1"), CatalogOf("CA1", "CA9999")), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0106", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal("title", finding.Details!.Subject);
        Assert.Contains("adds CA9999", finding.Message, StringComparison.Ordinal);
        Assert.Equal("gh pr edit 9 --title 'feat: add a rule'", finding.Details.FixCommand);
        Assert.Empty(outcome.Advisory);
        Assert.Null(outcome.Problem);
    }

    [Theory]
    [InlineData("feat: add a rule")]
    [InlineData("feat!: add a rule")]
    [InlineData("feat(gate): add a rule")]
    public async Task A_feat_that_adds_a_rule_id_is_cleanAsync(string title)
        => Assert.Empty((await new GateSignalsRule().CheckAsync(CatalogContext(title, CatalogOf("CA1"), CatalogOf("CA1", "CA9999")), Token)).Findings);

    [Fact]
    public async Task A_breaking_fix_that_adds_a_rule_id_is_a_findingAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(CatalogContext("fix!: add a rule", CatalogOf("CA1"), CatalogOf("CA1", "CA9999")), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("gh pr edit 9 --title 'feat!: add a rule'", finding.Details!.FixCommand);
    }

    [Fact]
    public async Task A_catalog_that_loses_an_id_is_cleanAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(CatalogContext("fix: drop a rule", CatalogOf("CA1", "CA2"), CatalogOf("CA1")), Token)).Findings);

    [Fact]
    public async Task A_catalog_added_at_the_head_adds_every_idAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(Context("fix: x", _catalogPath, Files(Catalog, baseText: null, CatalogOf("CA1", "CA2"))), Token);

        AssertAddsEach(outcome, "CA1", "CA2");
    }

    // The fake models a git that has a directory of the catalog's name at the base: the files under the directory are served
    // at base:<catalog>/old.json, and the read of base:<catalog> itself answers null, as ReadAtAsync does for a directory.
    // The rule must then see no base file, as for a catalog that is new at the head.
    [Fact]
    public async Task A_catalog_file_that_replaces_a_base_directory_of_the_same_name_adds_every_idAsync()
    {
        Dictionary<string, string> files = Files(Catalog, baseText: null, CatalogOf("CA1", "CA2"));
        files[BaseSha + ":" + Catalog + "/old.json"] = CatalogOf("CA1");

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(Context("fix: x", _catalogPath, files), Token);

        AssertAddsEach(outcome, "CA1", "CA2");
    }

    [Fact]
    public async Task A_globalconfig_file_that_replaces_a_base_directory_of_the_same_name_raises_its_keysAsync()
    {
        Dictionary<string, string> files = Files(GlobalConfig, baseText: null, GlobalConfigOf(("CA1", "error")));
        files[BaseSha + ":" + GlobalConfig + "/old.globalconfig"] = GlobalConfigOf(("CA1", "error"));

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(Context("fix: x", _globalConfigPath, files), Token);

        Assert.Contains("raises CA1 to error", OneMessage(outcome), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_catalog_gone_at_the_head_is_cleanAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(CatalogContext("fix: x", CatalogOf("CA1"), headText: null), Token)).Findings);

    [Fact]
    public async Task A_raise_from_warning_to_error_is_a_findingAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext("fix: x", GlobalConfigOf(("CA1003", "warning")), GlobalConfigOf(("CA1003", "error"))), Token);

        Assert.Contains("raises CA1003 from warning to error", OneMessage(outcome), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("error")]
    [InlineData("warning")]
    public async Task A_new_key_at_warning_or_error_is_a_findingAsync(string severity)
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext("fix: x", GlobalConfigOf(("CA1", "error")), GlobalConfigOf(("CA1", "error"), ("CA2000", severity))), Token);

        Assert.Contains($"raises CA2000 to {severity}", OneMessage(outcome), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("suggestion")]
    [InlineData("silent")]
    [InlineData("none")]
    [InlineData("default")]
    [InlineData("bogus")]
    public async Task A_new_key_below_warning_or_with_an_unknown_value_is_cleanAsync(string severity)
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext("fix: x", GlobalConfigOf(("CA1", "error")), GlobalConfigOf(("CA1", "error"), ("CA2000", severity))), Token);

        Assert.Empty(outcome.Findings);
    }

    [Theory]
    [InlineData("error", "warning")]
    [InlineData("warning", "none")]
    [InlineData("error", "error")]
    [InlineData("warning", "default")]
    public async Task A_lowered_equal_or_unranked_severity_is_cleanAsync(string was, string now)
        => Assert.Empty((await new GateSignalsRule().CheckAsync(ConfigContext("fix: x", GlobalConfigOf(("CA1", was)), GlobalConfigOf(("CA1", now))), Token)).Findings);

    [Fact]
    public async Task A_removed_key_typed_fix_is_cleanAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(ConfigContext("fix: x", GlobalConfigOf(("CA1", "error"), ("CA2", "error")), GlobalConfigOf(("CA1", "error"))), Token)).Findings);

    [Theory]
    [InlineData("none")]
    [InlineData("silent")]
    [InlineData("suggestion")]
    public async Task A_globalconfig_deleted_at_the_head_drops_each_exemption_it_heldAsync(string severity)
    {
        string message = OneMessage(await new GateSignalsRule().CheckAsync(ConfigContext(
            "fix: x",
            GlobalConfigOf(("CA1", severity), ("CA2", severity), ("CA3", "error")),
            headText: null), Token));

        Assert.Contains($"drops the {severity} setting of CA1", message, StringComparison.Ordinal);
        Assert.Contains($"drops the {severity} setting of CA2", message, StringComparison.Ordinal);
        Assert.DoesNotContain("CA3", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_globalconfig_deleted_at_the_head_with_only_warning_and_error_keys_is_cleanAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(ConfigContext("fix: x", GlobalConfigOf(("CA1", "error"), ("CA2", "warning")), headText: null), Token)).Findings);

    [Fact]
    public async Task A_globalconfig_deleted_at_the_head_under_a_feat_title_is_cleanAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(ConfigContext("feat: x", GlobalConfigOf(("CA1", "none")), headText: null), Token)).Findings);

    [Fact]
    public async Task An_exemption_lifted_to_default_is_a_liftAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext("fix: x", GlobalConfigOf(("CA1234", "none")), GlobalConfigOf(("CA1234", "default"))), Token);

        string message = OneMessage(outcome);
        Assert.Contains("lifts the none setting of CA1234 to default", message, StringComparison.Ordinal);
        Assert.DoesNotContain("drops", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("none")]
    [InlineData("error")]
    public async Task An_unchanged_key_with_an_edit_elsewhere_in_the_file_is_cleanAsync(string severity)
    {
        string baseText = GlobalConfigOf(("CA1234", severity), ("CA5", "error"));
        string headText = GlobalConfigOf(("CA1234", severity), ("CA5", "warning"));

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext("fix: x", baseText, headText), Token);

        Assert.Empty(outcome.Findings);
    }

    // `default` has no rank, so only the comparison of the two values (trimmed, without regard to case) keeps it quiet.
    [Theory]
    [InlineData("Default", "default")]
    [InlineData("None", "none")]
    public async Task An_unchanged_key_that_differs_only_in_case_and_spacing_is_cleanAsync(string was, string now)
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext(
            "fix: x",
            "dotnet_diagnostic.CA1234.severity = " + was + "\n",
            "dotnet_diagnostic.CA1234.severity=" + now + "\n"), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_base_default_key_dropped_at_the_head_is_a_dropAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext("fix: x", GlobalConfigOf(("CA1234", "default")), "is_global = true\n"), Token);

        Assert.Contains("drops the default setting of CA1234", OneMessage(outcome), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_lowered_in_two_configured_globalconfigs_is_reported_onceAsync()
    {
        const string second = "src/Other/Other.globalconfig";
        Dictionary<string, string> files = Files(GlobalConfig, GlobalConfigOf(("CA1234", "none")), GlobalConfigOf(("CA1234", "default")));
        foreach (KeyValuePair<string, string> pair in Files(second, GlobalConfigOf(("CA1234", "none")), GlobalConfigOf(("CA1234", "default"))))
        {
            files[pair.Key] = pair.Value;
        }

        RunContext context = Context(
            "fix: x",
            [GlobalConfig, second],
            files,
            settings: SignalSettings(globalConfigs: [GlobalConfig, second]),
            headFiles: [Catalog, GlobalConfig, second]);

        string message = OneMessage(await new GateSignalsRule().CheckAsync(context, Token));

        Assert.Equal(1, CountOf(message, "CA1234"));
    }

    [Fact]
    public async Task A_key_both_dropped_and_raised_matches_only_the_raiseAsync()
    {
        string message = OneMessage(await new GateSignalsRule().CheckAsync(ConfigContext(
            "fix: x",
            "dotnet_diagnostic.CA1234.severity = none\n",
            "dotnet_diagnostic.CA1234.severity = error\n"), Token));

        Assert.Equal(1, CountOf(message, "CA1234"));
        Assert.Contains("raises CA1234", message, StringComparison.Ordinal);
        Assert.DoesNotContain("drops", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_raised_in_the_first_globalconfig_and_dropped_in_the_second_is_named_once_as_the_raiseAsync()
    {
        const string second = "src/Other/Other.globalconfig";
        Dictionary<string, string> files = Files(GlobalConfig, "dotnet_diagnostic.CA1234.severity = none\n", "dotnet_diagnostic.CA1234.severity = error\n");
        foreach (KeyValuePair<string, string> pair in Files(second, "dotnet_diagnostic.CA1234.severity = none\n", "is_global = true\n"))
        {
            files[pair.Key] = pair.Value;
        }

        RunContext context = Context(
            "fix: x",
            [GlobalConfig, second],
            files,
            settings: SignalSettings(globalConfigs: [GlobalConfig, second]),
            headFiles: [Catalog, GlobalConfig, second]);

        string message = OneMessage(await new GateSignalsRule().CheckAsync(context, Token));

        Assert.Equal(1, CountOf(message, "CA1234"));
        Assert.Contains("raises CA1234 from none to error", message, StringComparison.Ordinal);
        Assert.DoesNotContain("drops", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_written_twice_in_the_base_and_dropped_at_the_head_is_reported_onceAsync()
    {
        string message = OneMessage(await new GateSignalsRule().CheckAsync(ConfigContext(
            "fix: x",
            "dotnet_diagnostic.CA1234.severity = none\ndotnet_diagnostic.CA1234.severity = suggestion\n",
            "is_global = true\n"), Token));

        Assert.Equal(1, CountOf(message, "CA1234"));
    }

    private static int CountOf(string text, string value)
    {
        int count = 0;
        int at = text.IndexOf(value, StringComparison.Ordinal);
        while (at >= 0)
        {
            count++;
            at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal);
        }

        return count;
    }

    [Fact]
    public async Task A_globalconfig_new_at_the_head_raises_its_error_and_warning_keysAsync()
    {
        string message = OneMessage(await new GateSignalsRule().CheckAsync(ConfigContext("fix: x", baseText: null, GlobalConfigOf(("CA1", "error"), ("CA2", "suggestion"))), Token));

        Assert.Contains("raises dotnet_analyzer_diagnostic.severity to error", message, StringComparison.Ordinal);
        Assert.Contains("raises CA1 to error", message, StringComparison.Ordinal);
        Assert.DoesNotContain("CA2", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_category_key_is_named_by_its_categoryAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext(
            "fix: x",
            "dotnet_analyzer_diagnostic.category-Style.severity = suggestion\n",
            "dotnet_analyzer_diagnostic.category-Style.severity = warning\n"), Token);

        Assert.Contains("raises category-Style from suggestion to warning", OneMessage(outcome), StringComparison.Ordinal);
    }

    [Fact]
    public async Task More_than_five_signals_name_five_and_count_the_restAsync()
    {
        string[] ids = [.. Enumerable.Range(1, 8).Select(static n => "CA" + Count(n))];

        string message = OneMessage(await new GateSignalsRule().CheckAsync(CatalogContext("fix: x", CatalogOf(), CatalogOf(ids)), Token));

        for (int n = 1; n <= 5; n++)
        {
            Assert.Contains("adds CA" + Count(n), message, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("CA6", message, StringComparison.Ordinal);
        Assert.Contains("and 3 more", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Exactly_five_signals_are_all_named_without_a_countAsync()
    {
        string message = OneMessage(await new GateSignalsRule().CheckAsync(CatalogContext("fix: x", CatalogOf(), CatalogOf("A1", "A2", "A3", "A4", "A5")), Token));

        Assert.Contains("adds A5", message, StringComparison.Ordinal);
        Assert.DoesNotContain(" more", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Catalog_and_globalconfig_signals_come_together_in_one_findingAsync()
    {
        Dictionary<string, string> files = Files(Catalog, CatalogOf("CA1"), CatalogOf("CA1", "SYX1"));
        foreach (KeyValuePair<string, string> pair in Files(GlobalConfig, GlobalConfigOf(("CA1", "warning")), GlobalConfigOf(("CA1", "error"))))
        {
            files[pair.Key] = pair.Value;
        }

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(Context("fix: x", [Catalog, GlobalConfig], files), Token);

        string message = OneMessage(outcome);
        Assert.Contains("adds SYX1, raises CA1 from warning to error", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_gateSignals_the_rule_is_cleanAsync()
    {
        RunContext context = TypeRuleTestSupport.Context("fix: x", _catalogPath) with
        {
            Git = new FakeGitReader { Files = Files(Catalog, CatalogOf(), CatalogOf("CA1")) },
        };

        Assert.Empty((await new GateSignalsRule().CheckAsync(context, Token)).Findings);
    }

    [Fact]
    public async Task A_configured_file_that_the_diff_does_not_change_is_not_readAsync()
    {
        RunContext context = Context("fix: x", ["src/other.cs"], Files(Catalog, CatalogOf(), CatalogOf("CA1")));

        Assert.Empty((await new GateSignalsRule().CheckAsync(context, Token)).Findings);
    }

    [Fact]
    public async Task An_empty_diff_is_cleanAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(Context("fix: x", [], Files(Catalog, CatalogOf(), CatalogOf("CA1"))), Token)).Findings);

    [Fact]
    public async Task Without_a_git_reader_the_rule_is_cleanAsync()
    {
        RunContext context = Context("fix: x", _catalogPath, Files(Catalog, CatalogOf(), CatalogOf("CA1")), withGit: false);

        Assert.Empty((await new GateSignalsRule().CheckAsync(context, Token)).Findings);
    }

    [Fact]
    public async Task The_backlog_dialect_has_no_type_and_is_cleanAsync()
    {
        RunContext context = Context(
            "BL-1: x",
            _catalogPath,
            Files(Catalog, CatalogOf(), CatalogOf("CA1")),
            SignalSettings(dialect: "backlog"));

        Assert.Empty((await new GateSignalsRule().CheckAsync(context, Token)).Findings);
    }

    [Theory]
    [InlineData("Add a rule")]
    [InlineData("fix:no space")]
    public async Task A_title_that_is_not_conventional_is_cleanAsync(string title)
        => Assert.Empty((await new GateSignalsRule().CheckAsync(CatalogContext(title, CatalogOf(), CatalogOf("CA1")), Token)).Findings);

    [Theory]
    [InlineData("dependabot/nuget/x")]
    [InlineData("release-please--branches--master")]
    public async Task A_bot_branch_is_not_exempt_so_a_fix_deps_that_adds_a_rule_id_is_a_findingAsync(string branch)
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(CatalogContext("fix(deps): bump analyzers", CatalogOf("CA1"), CatalogOf("CA1", "CA9999"), branch), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("gh pr edit 9 --title 'feat(deps): bump analyzers'", finding.Details!.FixCommand);
    }

    [Fact]
    public async Task A_feat_deps_that_adds_a_rule_id_is_cleanAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(CatalogContext("feat(deps): bump analyzers", CatalogOf("CA1"), CatalogOf("CA1", "CA9999"), "dependabot/nuget/x"), Token)).Findings);

    [Theory]
    [InlineData(true, "head")]
    [InlineData(false, "base")]
    public async Task An_invalid_catalog_is_a_SYG_CATALOG_problem_that_names_the_path_and_the_revisionAsync(bool brokenHead, string revision)
    {
        const string broken = "{ not json";
        RunContext context = Context(
            "fix: x",
            _catalogPath,
            Files(Catalog, brokenHead ? CatalogOf("CA1") : broken, brokenHead ? broken : CatalogOf("CA1")));

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.Empty(outcome.Findings);
        ToolProblem problem = Assert.IsType<ToolProblem>(outcome.Problem);
        Assert.Equal("SYG-CATALOG", problem.Id);
        Assert.Contains(Catalog, problem.Message, StringComparison.Ordinal);
        Assert.Contains(revision, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_invalid_catalog_under_a_feat_title_is_never_read_and_is_cleanAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(CatalogContext("feat: x", "{ not json", "{ not json"), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    // The plan's case, 3.2: the lab's six rule-adding feat commits pass, the same diffs typed fix fire. The diffs are the
    // catalog of this repository's format with the added id, and the globalconfig line that gives the new rule its severity.
    public static TheoryData<string, string> RuleAddingCommits
    {
        get
        {
            return new TheoryData<string, string>
            {
                { "SY0201", "feat(lint): SY0201 flags a banned call" },
                { "SYA1201", "feat(arch): SYA1201 duplicate detector" },
                { "SYT0301", "feat(test): SYT0301 tier of a test" },
                { "SYG0106", "feat(git): SYG0106 a stricter gate not typed feat" },
                { "SYD0101", "feat(docs): SYD0101 size of a formal collection" },
                { "CA2025", "feat(deps): CA2025 comes into the policy" },
            };
        }
    }

    [Theory]
    [MemberData(nameof(RuleAddingCommits))]
    public async Task The_rule_adding_commits_typed_feat_passAsync(string id, string title)
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(RuleAdded(id, title), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Theory]
    [MemberData(nameof(RuleAddingCommits))]
    public async Task The_same_rule_adding_diffs_typed_fix_fireAsync(string id, string title)
    {
        string fixTitle = "fix" + title["feat".Length..];

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(RuleAdded(id, fixTitle), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Contains("adds " + id, finding.Message, StringComparison.Ordinal);
        Assert.Contains("'feat", finding.Details!.FixCommand, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_loosening_typed_fix_passes_where_the_same_diff_in_reverse_typed_fix_firesAsync()
    {
        string strict = GlobalConfigOf(("CA1003", "error"), ("CA1005", "error"), ("SY0101", "warning"));
        string loose = GlobalConfigOf(("CA1003", "warning"), ("SY0101", "none"));

        RuleOutcome loosening = await new GateSignalsRule().CheckAsync(ConfigContext("fix(policy): relax CA1003, drop CA1005, switch SY0101 off", strict, loose), Token);
        RuleOutcome tightening = await new GateSignalsRule().CheckAsync(ConfigContext("fix(policy): relax CA1003, drop CA1005, switch SY0101 off", loose, strict), Token);

        Assert.Empty(loosening.Findings);
        string message = OneMessage(tightening);
        Assert.Contains("raises CA1003 from warning to error", message, StringComparison.Ordinal);
        Assert.Contains("raises SY0101 from none to warning", message, StringComparison.Ordinal);
        Assert.Contains("raises CA1005 to error", message, StringComparison.Ordinal);
    }

    private const string Every = "dotnet_analyzer_diagnostic.severity = error\n";

    [Theory]
    [InlineData("none")]
    [InlineData("silent")]
    [InlineData("suggestion")]
    public async Task A_removed_key_below_warning_drops_the_setting_and_is_a_findingAsync(string severity)
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext("fix: x", GlobalConfigOf(("CA1234", severity)), GlobalConfigOf()), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Contains($"drops the {severity} setting of CA1234", finding.Message, StringComparison.Ordinal);
        Assert.Equal("gh pr edit 9 --title 'feat: x'", finding.Details!.FixCommand);
    }

    // GlobalConfigOf puts `dotnet_analyzer_diagnostic.severity = error` in the head, so the rule that loses its warning falls
    // back to an error: stricter than the warning it ran at.
    [Fact]
    public async Task A_removed_warning_key_under_a_global_error_is_a_findingAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext("fix: x", GlobalConfigOf(("CA1234", "warning")), GlobalConfigOf()), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Contains("drops the warning setting of CA1234 under error", finding.Message, StringComparison.Ordinal);
        Assert.Equal("gh pr edit 9 --title 'feat: x'", finding.Details!.FixCommand);
    }

    [Theory]
    [InlineData("")]
    [InlineData("dotnet_analyzer_diagnostic.severity = warning\n")]
    [InlineData("dotnet_analyzer_diagnostic.severity = none\n")]
    [InlineData("dotnet_analyzer_diagnostic.category-Design.severity = error\n")]
    public async Task A_removed_warning_key_without_a_global_error_stays_cleanAsync(string head)
    {
        // The same extra line stands in the base, so that only the dropped key is under test.
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext(
            "fix: x",
            "dotnet_diagnostic.CA1234.severity = warning\n" + head,
            "is_global = true\n" + head), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_removed_error_key_stays_clean_even_under_a_global_errorAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(ConfigContext("fix: x", GlobalConfigOf(("CA1234", "error")), GlobalConfigOf()), Token)).Findings);

    [Fact]
    public async Task A_global_error_added_in_the_same_change_counts_for_the_dropped_warning_keyAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext(
            "fix: x",
            "dotnet_diagnostic.CA1234.severity = warning\n",
            "is_global = true\ndotnet_analyzer_diagnostic.severity = error\n"), Token);

        string message = OneMessage(outcome);
        Assert.Contains("drops the warning setting of CA1234 under error", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refactoring_key_raised_to_warning_is_a_raise_from_refactoringAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext(
            "fix: x",
            "dotnet_diagnostic.IDE0001.severity = refactoring\n",
            "dotnet_diagnostic.IDE0001.severity = warning\n"), Token);

        Assert.Contains("raises IDE0001 from refactoring to warning", OneMessage(outcome), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refactoring_key_dropped_is_a_drop_of_a_silent_settingAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext("fix: x", "dotnet_diagnostic.IDE0001.severity = refactoring\n", "is_global = true\n"), Token);

        Assert.Contains("drops the refactoring setting of IDE0001", OneMessage(outcome), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("silent", "refactoring")]
    [InlineData("refactoring", "silent")]
    [InlineData("Refactoring", "refactoring")]
    public async Task Refactoring_and_silent_rank_the_same_so_swapping_them_is_cleanAsync(string was, string now)
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext(
            "fix: x",
            "dotnet_diagnostic.IDE0001.severity = " + was + "\n",
            "dotnet_diagnostic.IDE0001.severity = " + now + "\n"), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task This_repositorys_shape_dropping_the_CA1000_none_line_is_a_findingAsync()
    {
        const string baseText = "is_global = true\n" + Every + "dotnet_diagnostic.CA1000.severity = none\n";
        const string headText = "is_global = true\n" + Every;

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext("fix: tighten", baseText, headText), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Contains("drops the none setting of CA1000", finding.Message, StringComparison.Ordinal);
        Assert.Equal("gh pr edit 9 --title 'feat: tighten'", finding.Details!.FixCommand);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("bogus")]
    public async Task A_base_without_a_rank_raised_to_error_is_a_findingAsync(string was)
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext("fix: x", GlobalConfigOf(("CA1", was)), GlobalConfigOf(("CA1", "error"))), Token);

        Assert.Contains("raises CA1 to error", OneMessage(outcome), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("bogus")]
    public async Task A_base_without_a_rank_raised_to_suggestion_is_cleanAsync(string was)
        => Assert.Empty((await new GateSignalsRule().CheckAsync(ConfigContext("fix: x", GlobalConfigOf(("CA1", was)), GlobalConfigOf(("CA1", "suggestion"))), Token)).Findings);

    [Fact]
    public async Task A_mixed_case_head_key_with_an_inline_comment_raised_to_error_is_a_findingAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ConfigContext(
            "fix: x",
            "dotnet_diagnostic.CA1234.severity = none\n",
            "DOTNET_DIAGNOSTIC.ca1234.SEVERITY: Error # why\n"), Token);

        Assert.Contains("raises ca1234 from none to Error", OneMessage(outcome), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_catalog_with_no_rules_array_is_a_SYG_CATALOG_problem_at_the_headAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(CatalogContext("fix: x", CatalogOf("CA1"), """{ "schemaVersion": 1 }"""), Token);

        ToolProblem problem = Assert.IsType<ToolProblem>(outcome.Problem);
        Assert.Equal("SYG-CATALOG", problem.Id);
        Assert.Contains("head", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_catalog_with_a_non_object_root_is_a_SYG_CATALOG_problem_at_the_baseAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(CatalogContext("fix: x", "[]", CatalogOf("CA1")), Token);

        ToolProblem problem = Assert.IsType<ToolProblem>(outcome.Problem);
        Assert.Equal("SYG-CATALOG", problem.Id);
        Assert.Contains("base", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_catalog_path_that_is_not_at_the_head_and_not_deleted_is_a_SYG_SETTINGS_problemAsync()
    {
        RunContext context = Context("fix: x", _catalogPath, Files(Catalog, CatalogOf(), CatalogOf("CA1")), headFiles: [GlobalConfig]);

        ToolProblem problem = Assert.IsType<ToolProblem>((await new GateSignalsRule().CheckAsync(context, Token)).Problem);

        Assert.Equal("SYG-SETTINGS", problem.Id);
        Assert.Contains(Catalog, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_globalconfig_entry_that_is_not_at_the_head_and_not_deleted_is_a_SYG_SETTINGS_problemAsync()
    {
        RunContext context = Context("fix: x", _globalConfigPath, Files(GlobalConfig, "x", "y"), headFiles: [Catalog]);

        ToolProblem problem = Assert.IsType<ToolProblem>((await new GateSignalsRule().CheckAsync(context, Token)).Problem);

        Assert.Equal("SYG-SETTINGS", problem.Id);
        Assert.Contains(GlobalConfig, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_configured_path_deleted_in_this_change_is_no_settings_problemAsync()
    {
        RunContext context = Context(
            "fix: x",
            [Catalog, GlobalConfig],
            Files(GlobalConfig, GlobalConfigOf(("CA1", "error")), headText: null),
            deleted: [Catalog, GlobalConfig]);

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.Null(outcome.Problem);
        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_directory_name_as_the_catalog_is_a_SYG_SETTINGS_problemAsync()
    {
        RunContext context = Context(
            "fix: x",
            [Catalog],
            Files(Catalog, CatalogOf(), CatalogOf("CA1")),
            headFiles: [Catalog, GlobalConfig]);
        context = context with
        {
            Settings = SignalSettings(catalog: "catalog"),
        };

        ToolProblem problem = Assert.IsType<ToolProblem>((await new GateSignalsRule().CheckAsync(context, Token)).Problem);

        Assert.Equal("SYG-SETTINGS", problem.Id);
        Assert.Contains("catalog", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_catalog_moved_to_the_configured_path_names_only_the_new_idAsync()
    {
        const string oldPath = "old/rules.json";
        Dictionary<string, string> files = Files(Catalog, baseText: null, CatalogOf("CA1", "CA2", "SYX9"));
        files[BaseSha + ":" + oldPath] = CatalogOf("CA1", "CA2");
        RunContext context = Context("fix: move", [oldPath, Catalog], files, deleted: [oldPath]);

        string message = OneMessage(await new GateSignalsRule().CheckAsync(context, Token));

        Assert.Contains("adds SYX9", message, StringComparison.Ordinal);
        Assert.DoesNotContain("CA1", message, StringComparison.Ordinal);
        Assert.DoesNotContain("CA2", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_deleted_candidates_with_the_same_file_name_make_every_head_id_newAsync()
    {
        Dictionary<string, string> files = Files(Catalog, baseText: null, CatalogOf("CA1", "CA2"));
        files[BaseSha + ":old/rules.json"] = CatalogOf("CA1", "CA2");
        files[BaseSha + ":older/rules.json"] = CatalogOf("CA1", "CA2");
        RunContext context = Context("fix: move", ["old/rules.json", "older/rules.json", Catalog], files, deleted: ["old/rules.json", "older/rules.json"]);

        AssertAddsEach(await new GateSignalsRule().CheckAsync(context, Token), "CA1", "CA2");
    }

    [Fact]
    public async Task A_feat_title_with_a_wrong_settings_path_is_clean_because_the_check_runs_only_for_other_typesAsync()
    {
        RunContext context = Context("feat: x", _catalogPath, Files(Catalog, CatalogOf(), CatalogOf("CA1")), headFiles: []);

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.Null(outcome.Problem);
        Assert.Empty(outcome.Findings);
    }

    private static RunContext RuleAdded(string id, string title)
    {
        string[] paths = [Catalog, GlobalConfig];
        Dictionary<string, string> files = Files(Catalog, CatalogOf("CA1003", "SY0101"), CatalogOf("CA1003", "SY0101", id));
        foreach (KeyValuePair<string, string> pair in Files(
            GlobalConfig,
            GlobalConfigOf(("CA1003", "error")),
            GlobalConfigOf(("CA1003", "error"), (id, "suggestion"))))
        {
            files[pair.Key] = pair.Value;
        }

        return Context(title, paths, files);
    }
}
