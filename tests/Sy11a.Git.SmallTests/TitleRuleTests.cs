using Sy11a.Gate;
using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.DialectRuleTestSupport;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0102, the title of the pull request against the dialect (0010 R-012, R-030, R-031, R-032, S-5): when it fires, the fix
/// command and the key-mismatch advisory of the backlog dialect.
/// </summary>
public sealed class TitleRuleTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_title_without_a_type_is_a_finding_with_a_gh_pr_edit_fix_when_the_pull_request_has_a_numberAsync()
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("feat/x", "update", number: 7), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0102", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.NotNull(finding.Details);
        Assert.Equal(1, finding.StartLine);
        Assert.Equal("title", finding.Details.Subject);
        Assert.Equal("needs-operator", finding.Details.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
        Assert.Equal("gh pr edit 7 --title '<type>: update'", finding.Details.FixCommand);
        Assert.Contains("`update`", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_merged_pull_request_gets_a_fix_that_needs_the_operator_on_a_shared_refAsync()
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("feat/x", "update", number: 7, state: "MERGED"), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
        Assert.Equal("gh pr edit 7 --title '<type>: update'", finding.Details.FixCommand);
    }

    [Fact]
    public async Task Under_the_backlog_dialect_a_title_proposal_with_the_key_placeholder_needs_the_operatorAsync()
    {
        RuleOutcome keyless = await new TitleRule().CheckAsync(Context("feat/x", "update", number: 7, settings: BacklogSettings), Token);
        RuleOutcome keyed = await new TitleRule().CheckAsync(Context("bl/5-x", "update", number: 7, settings: BacklogSettings), Token);

        Assert.Equal("needs-operator", Assert.Single(keyless.Findings).Details!.FixSafety);
        Assert.Equal("safe", Assert.Single(keyed.Findings).Details!.FixSafety);
    }

    [Theory]
    [InlineData("OPEN")]
    [InlineData("CLOSED")]
    public async Task A_pull_request_that_is_not_merged_keeps_the_safe_fix_when_the_proposal_has_no_placeholderAsync(string state)
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("bl/5-x", "update", number: 7, settings: BacklogSettings, state: state), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("safe", finding.Details!.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
    }

    [Fact]
    public async Task A_dependabot_head_read_through_a_pull_request_exempts_the_titleAsync()
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("dependabot/nuget/x", "Bump x from 1 to 2", number: 7), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_planned_title_gets_a_gh_pr_create_fixAsync()
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("feat/x", "update"), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("gh pr create --title '<type>: update'", finding.Details!.FixCommand);
    }

    [Fact]
    public async Task A_title_keeps_the_type_the_scope_and_the_mark_it_hasAsync()
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("feat/x", "feat(git)!:fix it"), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("gh pr create --title 'feat(git)!: fix it'", finding.Details!.FixCommand);
    }

    [Fact]
    public async Task A_title_with_a_quote_and_a_command_substitution_is_a_literal_in_the_fixAsync()
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("feat/x", "it's $(id)", number: 3), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("gh pr edit 3 --title '<type>: it'\\''s $(id)'", finding.Details!.FixCommand);
    }

    [Theory]
    [InlineData("feat: x")]
    [InlineData("docs(0005,0003): x")]
    [InlineData("fix(git)!: x")]
    public async Task A_conventional_title_gives_no_findingAsync(string title)
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("feat/x", title), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Theory]
    [InlineData("BL-1+BL-2: x")]
    [InlineData("BL-1 + BL-2: x")]
    [InlineData("BL-1,BL-2: x")]
    [InlineData("BL-1, BL-2: x")]
    public async Task A_backlog_title_takes_its_keys_with_or_without_spaces_around_the_separatorAsync(string title)
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("bl/1-x", title, settings: BacklogSettings), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task The_backlog_form_in_the_message_says_that_the_spaces_around_the_separator_are_optionalAsync()
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("bl/1-x", "update", settings: BacklogSettings), Token);

        Assert.Contains(
            "several keys separated by `+` or `,`; spaces around them are optional",
            Assert.Single(outcome.Findings).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_release_title_is_exemptAsync()
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("release-please--branches--master", "chore(master): release 0.30.1"), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_dependabot_branch_exempts_its_titleAsync()
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("dependabot/nuget/x", "Bump x from 1 to 2"), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task Without_a_pull_request_text_the_rule_is_not_checkedAsync()
    {
        RunResult result = await RuleRunner.RunAsync([new TitleRule()], Context("feat/x", title: null), Token);

        Assert.Empty(result.Findings);
        NotCheckedRule skipped = Assert.Single(result.NotChecked);
        Assert.Equal("SYG0102", skipped.RuleId);
    }

    [Fact]
    public async Task S5_a_backlog_title_whose_keys_miss_the_branch_key_is_no_finding_and_one_key_mismatch_advisoryAsync()
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("bl/279-resolver-root", "BL-153 + BL-154: resolver root", settings: BacklogSettings), Token);

        Assert.Empty(outcome.Findings);
        AdvisorySignal signal = Assert.Single(outcome.Advisory);
        Assert.Equal("key-mismatch", signal.Kind);
        Assert.Contains("279", signal.Message, StringComparison.Ordinal);
        Assert.Contains("153, 154", signal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("bl/153-resolver-root")]
    [InlineData("bl/154-resolver-root")]
    public async Task A_backlog_title_that_holds_the_branch_key_has_no_advisoryAsync(string branch)
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context(branch, "BL-153 + BL-154: resolver root", settings: BacklogSettings), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task A_backlog_title_on_a_branch_that_is_not_a_backlog_branch_has_no_advisoryAsync()
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("feat/x", "BL-1: x", settings: BacklogSettings), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task Under_the_backlog_dialect_a_conventional_title_is_a_finding_that_proposes_the_branch_keyAsync()
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("bl/279-resolver-root", "feat: resolver root", number: 9, settings: BacklogSettings), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0102", finding.RuleId);
        Assert.Equal("gh pr edit 9 --title 'BL-279: resolver root'", finding.Details!.FixCommand);
    }

    [Fact]
    public async Task The_conventional_dialect_does_not_read_a_backlog_title_as_oneAsync()
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("feat/x", "BL-1: x"), Token);

        _ = Assert.Single(outcome.Findings);
    }

    [Fact]
    public void The_rule_is_SYG0102_and_needs_the_pull_request_text()
    {
        TitleRule rule = new();

        Assert.Equal("SYG0102", rule.Info.Id);
        Assert.Equal(RuleInputs.PullRequestText, rule.Needs);
    }

    [Fact]
    public async Task A_title_with_a_capitalised_type_proposes_the_type_placeholder_and_keeps_the_subjectAsync()
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("feat/x", "Feat: x", number: 7), Token);

        Assert.Equal("gh pr edit 7 --title '<type>: x'", Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Fact]
    public async Task A_title_with_a_colon_inside_the_subject_keeps_the_whole_subjectAsync()
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("feat/x", "Update: the thing: more", number: 7), Token);

        Assert.Equal("gh pr edit 7 --title '<type>: the thing: more'", Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Fact]
    public async Task The_form_in_the_message_lists_the_types_of_the_dialectAsync()
    {
        RuleOutcome outcome = await new TitleRule().CheckAsync(Context("feat/x", "update", number: 7), Token);

        Assert.Contains(Dialects.ConventionalTypesText, Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }
}
