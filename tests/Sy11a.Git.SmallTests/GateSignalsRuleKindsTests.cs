using Sy11a.Gate;
using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.GateSignalsRuleTestSupport;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0106 and the rule-kinds file named in <c>gateSignals.ruleKinds</c> (0010 R-052, spec C-6): a rule that moves from warn to
/// block, or loses its warn entry (an unknown rule blocks), makes the gate stricter. Everything else in the file is quiet. The
/// premise, that an id with no entry blocks, is pinned in <c>Sy11a.Gate.Tests.ProfileEffectsTests</c>.
/// </summary>
public sealed class GateSignalsRuleKindsTests
{
    private static readonly string[] _kindsPath = [RuleKindsPath];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string[] HeadFiles => [Catalog, GlobalConfig, RuleKindsPath];

    private static RunContext KindsContext(string title, string? baseText, string? headText)
    {
        return Context(
            title,
            _kindsPath,
            Files(RuleKindsPath, baseText, headText),
            SignalSettings(ruleKinds: RuleKindsPath),
            headFiles: HeadFiles);
    }

    private static string Entry(string id, string kind, string effect, string? variant)
    {
        string variantText = variant is null ? "null" : "\"" + variant + "\"";
        return "{ \"id\": \"" + id + "\", \"kind\": \"" + kind + "\", \"effect\": \"" + effect + "\", \"variant\": " + variantText + ", \"reason\": \"r\" }";
    }

    [Fact]
    public async Task A_rule_that_moves_from_warn_to_block_is_a_finding_that_says_blocksAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(KindsContext("fix: x", RuleKindsOf(("CA1", "warn")), RuleKindsOf(("CA1", "block"))), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Contains("the diff makes the gate stricter: blocks CA1;", finding.Message, StringComparison.Ordinal);
        Assert.Equal("gh pr edit 9 --title 'feat: x'", finding.Details!.FixCommand);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_removed_warn_entry_is_a_finding_because_an_unknown_rule_blocksAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(KindsContext("fix: x", RuleKindsOf(("CA1", "warn"), ("CA2", "block")), RuleKindsOf(("CA2", "block"))), Token);

        Assert.Contains("blocks CA1 (no entry: an unknown rule blocks)", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Several_rules_are_named_in_id_orderAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(KindsContext(
            "fix: x",
            RuleKindsOf(("CA1", "warn"), ("CA2", "warn"), ("CA3", "warn")),
            RuleKindsOf(("CA1", "block"), ("CA3", "block"))), Token);

        Assert.Contains("blocks CA1, blocks CA2 (no entry: an unknown rule blocks), blocks CA3", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_block_entry_is_cleanAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(KindsContext("fix: x", RuleKindsOf(("CA1", "block")), RuleKindsOf(("CA1", "block"), ("CA2", "block"))), Token)).Findings);

    [Fact]
    public async Task A_new_warn_entry_is_cleanAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(KindsContext("fix: x", RuleKindsOf(("CA1", "block")), RuleKindsOf(("CA1", "block"), ("CA2", "warn"))), Token)).Findings);

    [Fact]
    public async Task A_rule_that_moves_from_block_to_warn_is_cleanAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(KindsContext("fix: x", RuleKindsOf(("CA1", "block")), RuleKindsOf(("CA1", "warn"))), Token)).Findings);

    [Fact]
    public async Task A_removed_block_entry_is_cleanAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(KindsContext("fix: x", RuleKindsOf(("CA1", "block"), ("CA2", "block")), RuleKindsOf(("CA2", "block"))), Token)).Findings);

    [Fact]
    public async Task An_unchanged_warn_entry_is_cleanAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(KindsContext("fix: x", RuleKindsOf(("CA1", "warn")), RuleKindsOf(("CA1", "warn"))), Token)).Findings);

    [Fact]
    public async Task A_change_of_kind_on_a_warn_entry_is_cleanAsync()
    {
        string was = "[" + Entry("CA1", "quality", "warn", variant: null) + "]";
        string now = "[" + Entry("CA1", "consistency", "warn", "var-vs-explicit") + "]";

        Assert.Empty((await new GateSignalsRule().CheckAsync(KindsContext("fix: x", was, now), Token)).Findings);
    }

    [Fact]
    public async Task A_change_of_variant_on_a_warn_entry_is_cleanAsync()
    {
        string was = "[" + Entry("CA1", "consistency", "warn", "var-vs-explicit") + "]";
        string now = "[" + Entry("CA1", "consistency", "warn", "braces-always") + "]";

        Assert.Empty((await new GateSignalsRule().CheckAsync(KindsContext("fix: x", was, now), Token)).Findings);
    }

    [Fact]
    public async Task A_change_of_variant_on_a_block_entry_is_cleanAsync()
    {
        string was = "[" + Entry("CA1", "quality", "block", variant: null) + "]";
        string now = "[" + Entry("CA1", "quality", "block", "some-variant") + "]";

        Assert.Empty((await new GateSignalsRule().CheckAsync(KindsContext("fix: x", was, now), Token)).Findings);
    }

    [Fact]
    public async Task A_rule_kinds_file_new_at_the_head_is_cleanAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(KindsContext("fix: x", baseText: null, RuleKindsOf(("CA1", "block"), ("CA2", "warn"))), Token)).Findings);

    [Fact]
    public async Task A_warn_that_moves_to_block_typed_feat_is_cleanAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(KindsContext("feat: x", RuleKindsOf(("CA1", "warn")), RuleKindsOf(("CA1", "block"))), Token)).Findings);

    [Fact]
    public async Task A_head_that_names_no_rule_kinds_file_does_not_read_oneAsync()
    {
        RunContext context = Context(
            "fix: x",
            _kindsPath,
            Files(RuleKindsPath, RuleKindsOf(("CA1", "warn")), RuleKindsOf(("CA1", "block"))));

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
        Assert.DoesNotContain(Reads(context), static read => read.EndsWith(RuleKindsPath, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_rule_kinds_file_the_diff_does_not_change_is_not_readAsync()
    {
        RunContext context = Context(
            "fix: x",
            ["README.md"],
            Files(RuleKindsPath, RuleKindsOf(("CA1", "warn")), RuleKindsOf(("CA1", "block"))),
            SignalSettings(ruleKinds: RuleKindsPath),
            headFiles: HeadFiles);

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.Empty(outcome.Findings);
        Assert.DoesNotContain(Reads(context), static read => read.EndsWith(RuleKindsPath, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_rule_kinds_path_that_is_not_at_the_head_and_not_deleted_is_a_SYG_SETTINGS_problemAsync()
    {
        RunContext context = Context(
            "fix: x",
            _kindsPath,
            Files(RuleKindsPath, RuleKindsOf(("CA1", "warn")), RuleKindsOf(("CA1", "block"))),
            SignalSettings(ruleKinds: RuleKindsPath),
            headFiles: [Catalog, GlobalConfig]);

        ToolProblem problem = Assert.IsType<ToolProblem>((await new GateSignalsRule().CheckAsync(context, Token)).Problem);

        Assert.Equal("SYG-SETTINGS", problem.Id);
        Assert.Contains(RuleKindsPath, problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "head")]
    [InlineData(false, "base")]
    public async Task A_rule_kinds_file_that_is_no_JSON_is_a_SYG_CATALOG_problem_that_names_the_path_and_the_revisionAsync(bool brokenHead, string revision)
    {
        const string broken = "{ not json";
        string good = RuleKindsOf(("CA1", "warn"));

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(KindsContext("fix: x", brokenHead ? good : broken, brokenHead ? broken : good), Token);

        AssertProblem(outcome, RuleKindsPath, revision);
    }

    [Theory]
    [InlineData(true, "head")]
    [InlineData(false, "base")]
    public async Task A_rule_kinds_file_the_reader_refuses_is_a_SYG_CATALOG_problem_that_names_the_path_and_the_revisionAsync(bool brokenHead, string revision)
    {
        // Valid JSON, but not an array: RuleKinds.Parse refuses it.
        const string refused = "{ \"rules\": [] }";
        string good = RuleKindsOf(("CA1", "warn"));

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(KindsContext("fix: x", brokenHead ? good : refused, brokenHead ? refused : good), Token);

        AssertProblem(outcome, RuleKindsPath, revision);
    }

    [Theory]
    [InlineData("""[{ "id": "CA2", "kind": "quality", "effect": "warn", "variant": null, "reason": "r" }, { "id": "CA1", "kind": "quality", "effect": "warn", "variant": null, "reason": "r" }]""")]
    [InlineData("""[{ "id": "CA1", "kind": "style", "effect": "warn", "variant": null, "reason": "r" }]""")]
    [InlineData("""[{ "id": "CA1", "kind": "quality", "effect": "fail", "variant": null, "reason": "r" }]""")]
    public async Task Entries_the_reader_refuses_are_a_SYG_CATALOG_problem_at_the_headAsync(string refused)
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(KindsContext("fix: x", RuleKindsOf(("CA1", "warn")), refused), Token);

        AssertProblem(outcome, RuleKindsPath, "head");
    }

    [Fact]
    public async Task A_base_the_gate_cannot_read_is_named_before_a_head_it_cannot_readAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(KindsContext("fix: x", "{ not json", "{ also not json"), Token);

        AssertProblem(outcome, RuleKindsPath, "base");
    }

    [Fact]
    public async Task A_broken_rule_kinds_file_under_a_feat_title_is_never_read_and_is_cleanAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(KindsContext("feat: x", "{ not json", "{ not json"), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task Catalog_rule_kinds_and_globalconfig_signals_come_together_in_that_orderAsync()
    {
        Dictionary<string, string> files = Files(Catalog, CatalogOf("CA1"), CatalogOf("CA1", "SYX1"));
        _ = With(files, BaseSha, RuleKindsPath, RuleKindsOf(("CA1", "warn")));
        _ = With(files, HeadSha, RuleKindsPath, RuleKindsOf(("CA1", "block")));
        _ = With(files, BaseSha, GlobalConfig, GlobalConfigOf(("CA1", "warning")));
        _ = With(files, HeadSha, GlobalConfig, GlobalConfigOf(("CA1", "error")));
        RunContext context = Context(
            "fix: x",
            [Catalog, RuleKindsPath, GlobalConfig],
            files,
            SignalSettings(ruleKinds: RuleKindsPath),
            headFiles: HeadFiles);

        string message = Assert.Single((await new GateSignalsRule().CheckAsync(context, Token)).Findings).Message;

        Assert.Contains("adds SYX1, blocks CA1, raises CA1 from warning to error", message, StringComparison.Ordinal);
    }

    private static List<string> Reads(RunContext context) => Assert.IsType<FakeGitReader>(context.Git).Reads;

    private static void AssertProblem(RuleOutcome outcome, string path, string revision)
    {
        Assert.Empty(outcome.Findings);
        ToolProblem problem = Assert.IsType<ToolProblem>(outcome.Problem);
        Assert.Equal("SYG-CATALOG", problem.Id);
        Assert.Contains(path, problem.Message, StringComparison.Ordinal);
        Assert.Contains(revision, problem.Message, StringComparison.Ordinal);
    }
}
