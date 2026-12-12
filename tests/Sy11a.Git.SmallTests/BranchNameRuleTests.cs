using Sy11a.Gate;
using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.DialectRuleTestSupport;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0101, the branch name against the dialect (0010 R-012, R-030, R-031, R-032): when it fires, how the fix is graded and
/// what the fix command carries.
/// </summary>
public sealed class BranchNameRuleTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_branch_with_no_type_is_a_finding_whose_fix_needs_the_operator_for_its_placeholderAsync()
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context("wip", "feat: x"), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0101", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Contains("`wip`", finding.Message, StringComparison.Ordinal);
        Assert.NotNull(finding.Details);
        Assert.Equal("branch", finding.Details.Subject);
        Assert.Equal("needs-operator", finding.Details.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
        Assert.Equal("git branch -m 'wip' '<type>/wip'", finding.Details.FixCommand);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task A_branch_with_a_type_and_a_bad_slug_has_a_fix_without_a_placeholder_that_is_safe_while_it_is_not_pushedAsync()
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context("feature/My_Slug", title: null), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("safe", finding.Details!.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
    }

    [Theory]
    [InlineData("2024-cleanup", "BL-7: x", "safe")]
    [InlineData("2024-cleanup", "feat: x", "needs-operator")]
    [InlineData("feat/x", "BL-5: x", "safe")]
    public async Task Under_the_backlog_dialect_a_fix_with_the_key_placeholder_needs_the_operatorAsync(string branch, string title, string expected)
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context(branch, title, settings: BacklogSettings), Token);

        Assert.Equal(expected, Assert.Single(outcome.Findings).Details!.FixSafety);
    }

    [Fact]
    public async Task A_pushed_branch_is_a_finding_whose_fix_needs_the_operator_and_renames_a_shared_refAsync()
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context("wip", "feat: x", pushed: true), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.NotNull(finding.Details);
        Assert.Equal("needs-operator", finding.Details.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
    }

    [Fact]
    public async Task A_detached_head_is_listed_as_not_checked_with_its_reason_and_gives_no_findingAsync()
    {
        RunResult result = await RuleRunner.RunAsync([new BranchNameRule()], Context(branch: null, title: "feat: x"), Token);

        Assert.Empty(result.Findings);
        Assert.Empty(result.Advisory);
        NotCheckedRule skipped = Assert.Single(result.NotChecked);
        Assert.Equal("SYG0101", skipped.RuleId);
        Assert.Equal("no branch: a detached HEAD; pass --branch or --pr", skipped.Reason);
    }

    [Fact]
    public async Task A_branch_that_is_there_is_not_listed_as_not_checkedAsync()
    {
        RunResult result = await RuleRunner.RunAsync([new BranchNameRule()], Context("feat/x", title: null), Token);

        Assert.Empty(result.NotChecked);
        Assert.Empty(result.Findings);
    }

    [Fact]
    public async Task A_pull_request_number_makes_the_fix_needs_operator_on_a_shared_refAsync()
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context("wip", "feat: x", pushed: true, number: 7), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
    }

    [Fact]
    public async Task A_dependabot_head_read_through_a_pull_request_is_exemptAsync()
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context("dependabot/nuget/x", "Bump x from 1 to 2", pushed: true, number: 7), Token);

        Assert.Empty(outcome.Findings);
    }

    [Theory]
    [InlineData("release-please--branches--master")]
    [InlineData("dependabot/nuget/x")]
    public async Task A_bot_branch_is_exemptAsync(string branch)
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context(branch, "feat: x"), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_title_that_only_starts_like_a_release_title_does_not_exempt_the_branchAsync()
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context("wip", "chore(master): release the hounds"), Token);

        _ = Assert.Single(outcome.Findings);
    }

    [Fact]
    public async Task A_release_title_exempts_the_branchAsync()
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context("wip", "chore(master): release 0.30.1"), Token);

        Assert.Empty(outcome.Findings);
    }

    [Theory]
    [InlineData("feat/x")]
    [InlineData("feature/0010-dialects")]
    [InlineData("research/topic")]
    [InlineData("fix/nested/slug")]
    public async Task A_conventional_branch_gives_no_findingAsync(string branch)
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context(branch, title: null), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task The_rule_runs_without_a_pull_request_textAsync()
    {
        RunResult result = await RuleRunner.RunAsync([new BranchNameRule()], Context("wip", title: null), Token);

        _ = Assert.Single(result.Findings);
        Assert.Empty(result.NotChecked);
    }

    [Fact]
    public async Task A_branch_keeps_the_prefix_it_has_and_gets_a_clean_slugAsync()
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context("feature/My_Slug", title: null), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("git branch -m 'feature/My_Slug' 'feature/my-slug'", finding.Details!.FixCommand);
    }

    [Fact]
    public async Task A_branch_name_with_a_quote_is_quoted_for_the_shell_in_the_fixAsync()
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context("it's", title: null), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.StartsWith("git branch -m 'it'\\''s' ", finding.Details!.FixCommand, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_branch_name_with_a_command_substitution_stays_literal_in_the_fixAsync()
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context("$(id)", title: null), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.StartsWith("git branch -m '$(id)' ", finding.Details!.FixCommand, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Under_the_backlog_dialect_a_conventional_branch_is_a_finding_and_a_backlog_branch_is_cleanAsync()
    {
        RuleOutcome conventional = await new BranchNameRule().CheckAsync(Context("feat/x", "BL-5: x", settings: BacklogSettings), Token);
        RuleOutcome backlog = await new BranchNameRule().CheckAsync(Context("bl/5-x", "BL-5: x", settings: BacklogSettings), Token);

        Finding finding = Assert.Single(conventional.Findings);
        Assert.Equal("SYG0101", finding.RuleId);
        Assert.Equal("git branch -m 'feat/x' 'bl/5-x'", finding.Details!.FixCommand);
        Assert.Empty(backlog.Findings);
    }

    [Fact]
    public async Task A_backlog_proposal_drops_the_conventional_prefix_of_a_nested_slugAsync()
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context("feature/a/b", "BL-8: x", settings: BacklogSettings), Token);

        Assert.Equal("git branch -m 'feature/a/b' 'bl/8-a/b'", Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Theory]
    [InlineData("2024-cleanup", "BL-7: x", "git branch -m '2024-cleanup' 'bl/7-2024-cleanup'")]
    [InlineData("2024-cleanup", "feat: x", "git branch -m '2024-cleanup' 'bl/<NNN>-2024-cleanup'")]
    [InlineData("7-fix", "feat: x", "git branch -m '7-fix' 'bl/<NNN>-7-fix'")]
    public async Task A_backlog_proposal_takes_a_key_only_from_a_bl_branchAsync(string branch, string title, string expected)
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context(branch, title, settings: BacklogSettings), Token);

        Assert.Equal(expected, Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Fact]
    public async Task A_bl_branch_that_is_not_a_backlog_name_keeps_its_key_and_cleans_its_slugAsync()
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context("bl/12_x y", "feat: x", settings: BacklogSettings), Token);

        Assert.Equal("git branch -m 'bl/12_x y' 'bl/12-x-y'", Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Fact]
    public async Task A_call_without_a_branch_is_clean_and_does_not_throwAsync()
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context(branch: null, title: "feat: x"), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task The_form_in_the_message_lists_the_types_of_the_dialectAsync()
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context("wip", "feat: x"), Token);

        Assert.Contains(Dialects.ConventionalBranchPrefixesText, Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task S5_the_backlog_branch_of_a_stacked_pull_request_is_cleanAsync()
    {
        RuleOutcome outcome = await new BranchNameRule().CheckAsync(Context("bl/279-resolver-root", "BL-153 + BL-154: resolver root", settings: BacklogSettings), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public void The_rule_is_SYG0101_and_needs_the_branch()
    {
        BranchNameRule rule = new();

        Assert.Equal("SYG0101", rule.Info.Id);
        Assert.Equal(RuleInputs.Branch, rule.Needs);
    }
}
