using Sy11a.Gate;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0105, a test-only change typed fix (0010 R-051, R-012, R-031): the finding and its fix, the diffs it leaves alone and
/// the bot branch that R-012 does not exempt here.
/// </summary>
public sealed class TestOnlyFixRuleTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The run over the title and the changed paths; backlog: the settings of a repository with a backlog dialect.
    private static RunContext ContextOf(
        string title,
        string[] paths,
        string branch = "feature/x",
        string state = "OPEN",
        bool backlog = false)
    {
        return TypeRuleTestSupport.Context(
            title,
            paths,
            branch,
            state,
            backlog ? DialectRuleTestSupport.BacklogSettings : null);
    }

    [Fact]
    public void The_rule_is_SYG0105_and_needs_the_text_and_the_diff()
    {
        TestOnlyFixRule rule = new();

        Assert.Equal("SYG0105", rule.Info.Id);
        Assert.Equal(RuleInputs.PullRequestText | RuleInputs.Diff, rule.Needs);
    }

    [Fact]
    public async Task A_fix_on_test_paths_only_is_one_safe_finding_with_the_test_fixAsync()
    {
        RuleOutcome outcome = await new TestOnlyFixRule().CheckAsync(ContextOf("fix: flaky test", ["tests/X/a.cs", "src/Foo.Tests/b.cs"]), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0105", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal(1, finding.StartLine);
        Assert.Equal("title", finding.Details!.Subject);
        Assert.Equal("safe", finding.Details.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
        Assert.Equal("gh pr edit 9 --title 'test: flaky test'", finding.Details.FixCommand);
        Assert.Contains("test", finding.Message, StringComparison.Ordinal);
        Assert.Empty(outcome.Advisory);
        Assert.Null(outcome.GitHubUnavailable);
    }

    [Fact]
    public async Task The_scope_and_the_breaking_mark_are_kept_in_the_fixAsync()
    {
        RuleOutcome outcome = await new TestOnlyFixRule().CheckAsync(ContextOf("fix(git)!: flaky test", ["tests/a.cs"]), Token);

        Assert.Equal("gh pr edit 9 --title 'test(git)!: flaky test'", Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Fact]
    public async Task A_test_text_path_next_to_a_test_code_path_still_firesAsync()
    {
        RuleOutcome outcome = await new TestOnlyFixRule().CheckAsync(ContextOf("fix: x", ["tests/README.md", "tests/a.cs"]), Token);

        _ = Assert.Single(outcome.Findings);
    }

    [Fact]
    public async Task A_merged_pull_request_needs_the_operator_on_a_shared_refAsync()
    {
        RuleOutcome outcome = await new TestOnlyFixRule().CheckAsync(ContextOf("fix: x", ["tests/a.cs"], state: "MERGED"), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
    }

    [Theory]
    [InlineData("test: flaky test", "tests/a.cs")]
    [InlineData("feat: x", "tests/a.cs")]
    [InlineData("chore: x", "tests/a.cs")]
    [InlineData("fix: x", "tests/a.cs;src/a.cs")]
    [InlineData("fix: x", "tests/a.cs;docs/a.md")]
    [InlineData("fix: x", "tests/a.cs;.github/workflows/x.yml")]
    [InlineData("fix: x", "src/a.cs")]
    [InlineData("fix: x", "tests/README.md")]
    [InlineData("fix: x", "tests/README.md;tests/NOTES.md")]
    public async Task A_diff_or_a_type_the_rule_leaves_alone_is_cleanAsync(string title, string pathList)
    {
        RuleOutcome outcome = await new TestOnlyFixRule().CheckAsync(ContextOf(title, pathList.Split(';')), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task An_empty_diff_is_cleanAsync()
        => Assert.Empty((await new TestOnlyFixRule().CheckAsync(ContextOf("fix: x", []), Token)).Findings);

    [Theory]
    [InlineData("Fix the flaky test")]
    [InlineData("fix:no space")]
    public async Task A_title_that_is_not_conventional_is_cleanAsync(string title)
        => Assert.Empty((await new TestOnlyFixRule().CheckAsync(ContextOf(title, ["tests/a.cs"]), Token)).Findings);

    [Fact]
    public async Task The_backlog_dialect_has_no_type_and_is_cleanAsync()
    {
        Assert.Empty((await new TestOnlyFixRule().CheckAsync(ContextOf("fix: x", ["tests/a.cs"], backlog: true), Token)).Findings);
        Assert.Empty((await new TestOnlyFixRule().CheckAsync(ContextOf("BL-1: x", ["tests/a.cs"], backlog: true), Token)).Findings);
    }

    [Theory]
    [InlineData("release-please--branches--master")]
    [InlineData("dependabot/nuget/x")]
    public async Task A_bot_branch_is_not_exempt_because_R012_does_not_name_this_ruleAsync(string branch)
    {
        RuleOutcome outcome = await new TestOnlyFixRule().CheckAsync(ContextOf("fix: flaky test", ["tests/a.cs"], branch), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0105", finding.RuleId);
    }

    [Fact]
    public async Task A_fix_on_a_test_project_file_alone_is_a_test_only_findingAsync()
    {
        RuleOutcome outcome = await new TestOnlyFixRule().CheckAsync(ContextOf("fix: x", ["tests/X/X.csproj"]), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0105", finding.RuleId);
        Assert.Equal("gh pr edit 9 --title 'test: x'", finding.Details!.FixCommand);
        Assert.Empty(outcome.Advisory);
    }
}
