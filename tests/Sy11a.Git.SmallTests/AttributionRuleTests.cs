using Sy11a.Gate;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0108, AI attribution in commits, the title and the body (0010 R-061, R-012, R-003, S-3): the subject and the line of
/// each finding, and how the fix is graded by the pushed state of a commit and the state of the pull request.
/// </summary>
public sealed class AttributionRuleTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef01234567";
    private const string Trailer = "Claude-Session: https://claude.ai/code/session_x";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The run over the commits, the pull request text and the branch, before the pull request is created.
    private static RunContext ContextOf(
        IReadOnlyList<GitCommit> commits,
        PullRequestText? pullRequest = null,
        string? branch = "feature/x",
        IGitReader? git = null)
    {
        GitChange change = new(branch, "origin/master", "base", "head", commits, [], pullRequest);
        return PreCreateContext.For(change, git);
    }

    private static GitCommit Commit(string message) => new(Sha, [], message);

    private static PullRequestText Text(string title, string body, string? state = "OPEN", int? number = 7, string? head = "feature/x")
        => new(number, title, body, "master", head, state);

    [Fact]
    public void The_rule_is_SYG0108_and_needs_the_commits()
    {
        AttributionRule rule = new();

        Assert.Equal("SYG0108", rule.Info.Id);
        Assert.Equal(RuleInputs.Commits, rule.Needs);
    }

    [Fact]
    public async Task S3_a_pushed_commit_with_a_session_trailer_needs_the_operator_and_is_a_shared_refAsync()
    {
        GitCommit commit = Commit("feat: x\n\nbody\n" + Trailer);

        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([commit], git: new FakeGitReader { CommitPushed = true }), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0108", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal(4, finding.StartLine);
        Assert.Equal(string.Empty, finding.Path);
        Assert.NotNull(finding.Details);
        Assert.Equal("commit:" + Sha, finding.Details.Subject);
        Assert.Equal("needs-operator", finding.Details.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
        Assert.Equal(
            "GIT_SEQUENCE_EDITOR='sed -i -E '\\''s/^(pick|p) 0123456/reword 0123456/'\\''' "
            + "GIT_EDITOR='sed -i -e 4d' "
            + $"git rebase -i {Sha}~1",
            finding.Details.FixCommand);
        Assert.Contains("0123456", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_fix_of_a_commit_runs_without_an_editor_and_deletes_every_attribution_lineAsync()
    {
        GitCommit commit = Commit("feat: x\n\nbody\n" + Trailer + "\nmore\nCo-Authored-By: Claude <noreply@anthropic.com>\n");

        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([commit], git: new FakeGitReader { CommitPushed = false }), Token);

        Assert.Equal(2, outcome.Findings.Count);
        foreach (Finding finding in outcome.Findings)
        {
            string command = finding.Details!.FixCommand!;
            Assert.StartsWith("GIT_SEQUENCE_EDITOR=", command, StringComparison.Ordinal);
            Assert.Contains("GIT_EDITOR='sed -i -e 4d -e 6d' git rebase -i ", command, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task An_unpushed_commit_with_attribution_is_safeAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([Commit("feat: x\n\n" + Trailer)], git: new FakeGitReader { CommitPushed = false }), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal(3, finding.StartLine);
        Assert.Equal("safe", finding.Details!.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
    }

    [Fact]
    public async Task A_reader_that_fails_makes_the_commit_count_as_pushedAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([Commit("feat: x\n\n" + Trailer)], git: new FakeGitReader { PushedCheckFails = true }), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
    }

    [Fact]
    public async Task Without_a_git_reader_the_commit_counts_as_pushedAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([Commit("feat: x\n\n" + Trailer)], git: null), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
    }

    [Fact]
    public async Task A_commit_with_two_attribution_lines_is_one_finding_per_lineAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf(
            [Commit("feat: x\n\nCo-Authored-By: Claude <noreply@anthropic.com>\nGenerated with Claude Code")],
            git: new FakeGitReader()), Token);

        Assert.Equal<int>([3, 4], outcome.Findings.Select(static finding => finding.StartLine));
    }

    [Fact]
    public async Task A_clean_commit_and_a_human_co_author_give_no_findingAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf(
            [Commit("feat: x\n\nCo-Authored-By: Jane Doe <jane@example.com>")],
            Text("feat: x", "What and how verified."),
            git: new FakeGitReader { CommitPushed = true }), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
        Assert.Null(outcome.GitHubUnavailable);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task Only_the_commit_with_attribution_is_named_in_the_findingAsync()
    {
        GitCommit clean = new("a".PadRight(40, 'a'), [], "feat: a");
        GitCommit dirty = new("b".PadRight(40, 'b'), [], "feat: b\n\n" + Trailer);

        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([clean, dirty], git: new FakeGitReader()), Token);

        Assert.Equal("commit:" + dirty.Sha, Assert.Single(outcome.Findings).Details!.Subject);
    }

    [Fact]
    public async Task A_title_that_is_all_attribution_proposes_the_placeholder_and_needs_the_operator_before_mergeAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([], Text("Generated with Claude Code", "ok")), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("title", finding.Details!.Subject);
        Assert.Equal(1, finding.StartLine);
        Assert.Equal("needs-operator", finding.Details.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
        Assert.Equal("gh pr edit 7 --title '<type>: <subject>'", finding.Details.FixCommand);
        Assert.Contains("write a title without it", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_placeholder_title_of_a_merged_pull_request_needs_the_operator_on_a_shared_refAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([], Text("Generated with Claude Code", "ok", "MERGED")), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
        Assert.Equal("gh pr edit 7 --title '<type>: <subject>'", finding.Details.FixCommand);
    }

    [Fact]
    public async Task A_title_that_strips_to_its_type_alone_falls_back_to_the_placeholderAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([], Text("feat: claude.ai/code/session_x", "ok")), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
        Assert.Equal("gh pr edit 7 --title '<type>: <subject>'", finding.Details.FixCommand);
        Assert.Contains("write a title without it", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_scope_that_holds_a_colon_does_not_make_the_title_exactAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([], Text("feat(a:b): claude.ai/code/session_x", "ok")), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.Equal("gh pr edit 7 --title '<type>: <subject>'", finding.Details.FixCommand);
    }

    [Fact]
    public async Task A_scope_that_holds_a_colon_keeps_an_exact_title_safeAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([], Text("feat(a:b): x claude.ai/code/session_x", "ok")), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("safe", finding.Details!.FixSafety);
        Assert.Equal("gh pr edit 7 --title 'feat(a:b): x'", finding.Details.FixCommand);
    }

    [Fact]
    public async Task A_title_without_a_colon_that_strips_to_text_proposes_the_stripped_textAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([], Text("Update docs https://claude.ai/code/session_x", "ok")), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("safe", finding.Details!.FixSafety);
        Assert.Equal("gh pr edit 7 --title 'Update docs'", finding.Details.FixCommand);
        Assert.Contains("remove it from the title", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_title_with_a_session_link_mid_title_proposes_the_stripped_title_and_is_safe_before_mergeAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([], Text("feat: x (https://claude.ai/code/session_abc)", "ok")), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("title", finding.Details!.Subject);
        Assert.Equal(1, finding.StartLine);
        Assert.Equal("safe", finding.Details.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
        Assert.Equal("gh pr edit 7 --title 'feat: x'", finding.Details.FixCommand);
    }

    [Fact]
    public async Task A_stripped_title_of_a_merged_pull_request_needs_the_operator_on_a_shared_refAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([], Text("feat: x (https://claude.ai/code/session_abc)", "ok", "MERGED")), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
        Assert.Equal("gh pr edit 7 --title 'feat: x'", finding.Details.FixCommand);
    }

    [Fact]
    public async Task A_body_with_attribution_is_a_finding_on_its_line_that_is_safe_before_mergeAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([], Text("feat: x", "What.\n\nHow verified.\n" + Trailer)), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("body", finding.Details!.Subject);
        Assert.Equal(4, finding.StartLine);
        Assert.Equal("safe", finding.Details.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
        Assert.Equal("gh pr edit 7 --body-file <file>", finding.Details.FixCommand);
    }

    [Fact]
    public async Task A_planned_text_without_a_number_names_gh_pr_createAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([], Text("feat: x", Trailer, number: null)), Token);

        Assert.Equal("gh pr create --body-file <file>", Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Theory]
    [InlineData("MERGED")]
    [InlineData("merged")]
    public async Task Title_and_body_findings_of_a_merged_pull_request_need_the_operatorAsync(string state)
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([], Text("Generated with Claude Code", Trailer, state)), Token);

        Assert.Equal(2, outcome.Findings.Count);
        Assert.All(outcome.Findings, static finding =>
        {
            Assert.Equal("needs-operator", finding.Details!.FixSafety);
            Assert.True(finding.Details.FixSharedRef);
        });
    }

    [Theory]
    [InlineData("OPEN")]
    [InlineData("CLOSED")]
    [InlineData(null)]
    public async Task Title_and_body_findings_of_a_pull_request_that_is_not_merged_are_safeAsync(string? state)
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([], Text("feat: x (https://claude.ai/code/session_abc)", Trailer, state)), Token);

        Assert.Equal(2, outcome.Findings.Count);
        Assert.All(outcome.Findings, static finding => Assert.Equal("safe", finding.Details!.FixSafety));
    }

    [Fact]
    public async Task A_release_please_branch_gives_no_title_or_body_findingAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf(
            [Commit("chore: release\n\n" + Trailer)],
            Text("chore(master): release 1.0.0", Trailer, head: "release-please--branches--master"),
            branch: "release-please--branches--master",
            git: new FakeGitReader()), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_dependabot_branch_gives_no_findingAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf(
            [Commit("build(deps): bump x\n\n" + Trailer)],
            Text("Bump x from 1 to 2", Trailer, head: "dependabot/nuget/x"),
            branch: "dependabot/nuget/x",
            git: new FakeGitReader()), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_release_please_title_on_another_branch_is_exemptAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([], Text("chore(master): release 1.2.3", Trailer)), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task No_pull_request_means_only_commit_findingsAsync()
    {
        RuleOutcome outcome = await new AttributionRule().CheckAsync(ContextOf([Commit("feat: x\n" + Trailer)], pullRequest: null, git: new FakeGitReader()), Token);

        Assert.Equal("commit:" + Sha, Assert.Single(outcome.Findings).Details!.Subject);
    }
}
