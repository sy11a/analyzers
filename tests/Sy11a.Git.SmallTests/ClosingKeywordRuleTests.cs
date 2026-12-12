using Sy11a.Gate;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0112, a closing keyword that names a pull request (0010 R-065, R-067 <c>closing-non-default</c>, R-011, S-2): the
/// subject and line of each finding, the proposal, the grading by the state of the pull request, the calls to GitHub and the
/// advisory off the default branch.
/// </summary>
public sealed class ClosingKeywordRuleTests
{
    private const string S2Title = "fix(policy): fix #105 open";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static FakeReferenceReader ReaderWithPullRequests(params int[] numbers)
    {
        FakeReferenceReader reader = new();
        foreach (int number in numbers)
        {
            reader.Answers[(null, number)] = GitHubAnswer<bool>.Found(value: true);
        }

        return reader;
    }

    private static PullRequestText Text(
        string title,
        string body = "ok",
        string? state = "OPEN",
        int? number = 106,
        string? baseRef = "master")
        => new(number, title, body, baseRef, "feature/x", state);

    // The local-ci run over the pull request, with GitHub answering through the reader.
    private static RunContext ContextOf(
        PullRequestText pullRequest,
        IGitHubReader reader,
        IGitReader? git = null,
        string changeBase = "origin/master")
    {
        GitChange change = new("feature/x", changeBase, "base", "head", [], [], pullRequest);
        return new(change, GatePoint.LocalCi, reader, GitHubAvailable: true, TestRepositoryRoot.None)
        {
            Git = git ?? new FakeGitReader(),
        };
    }

    [Fact]
    public void The_rule_is_SYG0112_and_needs_the_text_and_GitHub()
    {
        ClosingKeywordRule rule = new();

        Assert.Equal("SYG0112", rule.Info.Id);
        Assert.Equal(RuleInputs.PullRequestText | RuleInputs.GitHub, rule.Needs);
    }

    [Fact]
    public async Task S2_a_title_that_closes_an_open_pull_request_is_one_safe_finding_on_the_title_lineAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(105);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text(S2Title), reader), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0112", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal(1, finding.StartLine);
        Assert.NotNull(finding.Details);
        Assert.Equal("title", finding.Details.Subject);
        Assert.Equal("safe", finding.Details.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
        Assert.Equal("gh pr edit 106 --title 'fix(policy): #105 open'", finding.Details.FixCommand);
        Assert.Contains("#105", finding.Message, StringComparison.Ordinal);
        Assert.Contains("'fix'", finding.Message, StringComparison.Ordinal);
        Assert.Empty(outcome.Advisory);
        Assert.Null(outcome.GitHubUnavailable);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_number_that_is_an_issue_passesAsync()
    {
        FakeReferenceReader reader = new();
        reader.Answers[(null, 105)] = GitHubAnswer<bool>.Found(value: false);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text(S2Title), reader), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.GitHubUnavailable);
    }

    [Fact]
    public async Task A_number_that_GitHub_does_not_know_passesAsync()
    {
        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text(S2Title), new FakeReferenceReader()), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.GitHubUnavailable);
    }

    [Fact]
    public async Task A_text_without_a_closing_reference_is_clean_and_asks_GitHub_nothingAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(105);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("feat: x (#105)", "See #105 and prefix #4."), reader), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
        Assert.Empty(reader.Calls);
    }

    [Fact]
    public async Task A_reference_in_the_body_is_a_body_finding_on_its_line_with_a_body_file_fixAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(105);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("feat: x", "What.\n\nfixes #105\nHow verified."), reader), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("body", finding.Details!.Subject);
        Assert.Equal(3, finding.StartLine);
        Assert.Equal("safe", finding.Details.FixSafety);
        Assert.Equal("gh pr edit 106 --body-file <file>", finding.Details.FixCommand);
    }

    [Fact]
    public async Task A_planned_text_without_a_number_names_gh_pr_createAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(105);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("feat: x", "fixes #105", number: null), reader), Token);

        Assert.Equal("gh pr create --body-file <file>", Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Theory]
    [InlineData("MERGED")]
    [InlineData("merged")]
    public async Task A_merged_pull_request_needs_the_operator_on_a_shared_refAsync(string state)
    {
        FakeReferenceReader reader = ReaderWithPullRequests(105);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text(S2Title, "fixes #105", state), reader), Token);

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
    public async Task A_pull_request_that_is_not_merged_is_safeAsync(string? state)
    {
        FakeReferenceReader reader = ReaderWithPullRequests(105);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text(S2Title, "ok", state), reader), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("safe", finding.Details!.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
    }

    [Fact]
    public async Task GitHub_is_asked_once_per_distinct_repository_and_number_and_the_owner_repo_is_passed_onAsync()
    {
        FakeReferenceReader reader = new();
        reader.Answers[(null, 5)] = GitHubAnswer<bool>.Found(value: true);
        reader.Answers[("sy11a/other", 5)] = GitHubAnswer<bool>.Found(value: true);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(
            Text("fix: fixes #5", "fixes #5\nfixes sy11a/other#5\ncloses #5"),
            reader), Token);

        Assert.Equal<(string?, int)>([(null, 5), ("sy11a/other", 5)], reader.Calls);
        Assert.Equal(4, outcome.Findings.Count);
    }

    [Fact]
    public async Task The_owner_repo_decides_whether_a_reference_is_a_pull_requestAsync()
    {
        FakeReferenceReader reader = new();
        reader.Answers[(null, 5)] = GitHubAnswer<bool>.Found(value: false);
        reader.Answers[("sy11a/other", 5)] = GitHubAnswer<bool>.Found(value: true);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("feat: x", "fixes #5\nfixes sy11a/other#5"), reader), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal(2, finding.StartLine);
    }

    [Fact]
    public async Task A_title_with_a_pull_request_and_an_issue_proposes_dropping_only_the_pull_request_keywordAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(1);
        reader.Answers[(null, 2)] = GitHubAnswer<bool>.Found(value: false);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("feat: x, fix #1 and fixes #2"), reader), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("gh pr edit 106 --title 'feat: x, #1 and fixes #2'", finding.Details!.FixCommand);
    }

    [Fact]
    public async Task A_title_that_starts_with_the_pull_request_keyword_proposes_the_placeholderAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(1);
        reader.Answers[(null, 2)] = GitHubAnswer<bool>.Found(value: false);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("fix #1 and fixes #2 now"), reader), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("gh pr edit 106 --title '<type>: <subject>'", finding.Details!.FixCommand);
        Assert.Equal("needs-operator", finding.Details.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
    }

    [Fact]
    public async Task A_keyword_that_is_the_type_asks_for_a_title_without_the_keywordAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(105);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("fix: #105 crash"), reader), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("gh pr edit 106 --title '<type>: <subject>'", finding.Details!.FixCommand);
        Assert.Contains("write a title without the keyword", finding.Message, StringComparison.Ordinal);
        Assert.Equal("needs-operator", finding.Details.FixSafety);
    }

    [Fact]
    public async Task The_second_of_two_equal_references_is_the_one_rewrittenAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(5);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("prefix-fix #5 fix #5"), reader), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("gh pr edit 106 --title 'prefix-fix #5 #5'", finding.Details!.FixCommand);
    }

    [Fact]
    public async Task The_message_names_the_repository_of_a_cross_repository_referenceAsync()
    {
        FakeReferenceReader reader = new();
        reader.Answers[("o/r", 5)] = GitHubAnswer<bool>.Found(value: true);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("feat: x", "closes o/r#5"), reader), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Contains("o/r#5", finding.Message, StringComparison.Ordinal);
        Assert.Contains("'closes'", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_pull_request_references_in_a_title_both_lose_their_keywordAsync()
    {
        FakeReferenceReader reader = new() { Fallback = GitHubAnswer<bool>.Found(value: true) };

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("x: fix #1, closes sy11a/o#2"), reader), Token);

        Assert.Equal(2, outcome.Findings.Count);
        Assert.All(outcome.Findings, static finding => Assert.Equal("gh pr edit 106 --title 'x: #1, sy11a/o#2'", finding.Details!.FixCommand));
    }

    [Fact]
    public async Task A_title_with_a_quote_is_shell_quoted_in_the_proposalAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(1);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("fix: it's fixes #1"), reader), Token);

        Assert.Equal("gh pr edit 106 --title 'fix: it'\\''s #1'", Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Fact]
    public async Task A_pull_request_that_names_itself_is_no_referenceAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(106);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("fix: x", "closes #106"), reader), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(reader.Calls);
    }

    [Fact]
    public async Task A_pull_request_that_names_itself_and_another_reports_only_the_otherAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(105, 106);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("fix: x", "closes #106\nfixes #105"), reader), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal(2, finding.StartLine);
        Assert.Equal<(string?, int)>([(null, 105)], reader.Calls);
    }

    [Theory]
    [InlineData("fixes ../..#5")]
    [InlineData("fixes ./.#5")]
    [InlineData("fixes -a/b#5")]
    [InlineData("fixes a_b/c#5")]
    [InlineData("fixes a/..#5")]
    public async Task An_owner_repo_outside_the_names_of_GitHub_is_no_referenceAsync(string body)
    {
        FakeReferenceReader reader = new() { Fallback = GitHubAnswer<bool>.Found(value: true) };

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("feat: x", body), reader), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(reader.Calls);
    }

    [Theory]
    [InlineData("fixes sy11a/other.repo_x-1#5")]
    [InlineData("fixes a/.github#5")]
    public async Task An_owner_repo_in_the_names_of_GitHub_is_a_referenceAsync(string body)
    {
        FakeReferenceReader reader = new() { Fallback = GitHubAnswer<bool>.Found(value: true) };

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("feat: x", body), reader), Token);

        _ = Assert.Single(outcome.Findings);
    }

    [Fact]
    public async Task A_default_branch_that_git_only_guessed_gives_no_advisory_and_GitHub_is_askedAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(1);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(
            Text("fixes #1", baseRef: "develop"),
            reader,
            new FakeGitReader { DefaultBaseRef = "origin/master", DefaultBaseDeclared = false }), Token);

        _ = Assert.Single(outcome.Findings);
        Assert.Empty(outcome.Advisory);
        Assert.Equal<(string?, int)>([(null, 1)], reader.Calls);
    }

    [Fact]
    public async Task An_issue_first_and_a_pull_request_later_in_a_title_proposes_dropping_the_later_keywordAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(1);
        reader.Answers[(null, 2)] = GitHubAnswer<bool>.Found(value: false);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("fix #2 and fix #1"), reader), Token);

        Assert.Equal("gh pr edit 106 --title 'fix #2 and #1'", Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Fact]
    public async Task While_the_title_placeholder_is_active_the_body_finding_keeps_its_own_messageAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(1, 5);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("fix #1 now", "closes #5"), reader), Token);

        Assert.Equal(2, outcome.Findings.Count);
        Finding title = Assert.Single(outcome.Findings, static finding => finding.Details!.Subject is "title");
        Finding body = Assert.Single(outcome.Findings, static finding => finding.Details!.Subject is "body");
        Assert.Contains("write a title without the keyword", title.Message, StringComparison.Ordinal);
        Assert.Contains("the body closes pull request #5 on merge: drop the keyword 'closes'", body.Message, StringComparison.Ordinal);
        Assert.Equal("gh pr edit 106 --body-file <file>", body.Details!.FixCommand);
        Assert.Equal("needs-operator", title.Details!.FixSafety);
        Assert.Equal("safe", body.Details.FixSafety);
    }

    [Fact]
    public async Task A_non_breaking_space_between_the_keyword_and_the_number_is_a_referenceAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(105);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text("feat: x", "fixes\u00a0#105"), reader), Token);

        _ = Assert.Single(outcome.Findings);
    }

    [Fact]
    public async Task Off_the_default_branch_each_reference_is_an_advisory_and_GitHub_is_not_askedAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(1, 2, 3);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(
            Text("fixes #1", "closes #2\nnothing\nfixes #3", baseRef: "develop"),
            reader,
            new FakeGitReader { DefaultBaseRef = "origin/master" }), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.GitHubUnavailable);
        Assert.Empty(reader.Calls);
        Assert.Equal(3, outcome.Advisory.Count);
        Assert.All(outcome.Advisory, static signal =>
        {
            Assert.Equal("closing-non-default", signal.Kind);
            Assert.Contains("develop", signal.Message, StringComparison.Ordinal);
        });
        Assert.Equal<int>([1, 1, 3], outcome.Advisory.Select(static signal => signal.Line));
        Assert.Contains("title", outcome.Advisory[0].Message, StringComparison.Ordinal);
        Assert.Contains("body", outcome.Advisory[1].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("master", "origin/master")]
    [InlineData("master", "master")]
    [InlineData("release/x", "origin/release/x")]
    public async Task On_the_default_branch_the_check_runs_as_usualAsync(string baseRef, string defaultRef)
    {
        FakeReferenceReader reader = ReaderWithPullRequests(105);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(
            Text(S2Title, baseRef: baseRef),
            reader,
            new FakeGitReader { DefaultBaseRef = defaultRef }), Token);

        _ = Assert.Single(outcome.Findings);
        Assert.Empty(outcome.Advisory);
        _ = Assert.Single(reader.Calls);
    }

    [Theory]
    [InlineData("origin/master")]
    [InlineData("master")]
    [InlineData("refs/remotes/origin/master")]
    [InlineData("0123456789abcdef0123456789abcdef01234567")]
    [InlineData("0123abc")]
    [InlineData("")]
    [InlineData("origin/HEAD")]
    [InlineData("HEAD")]
    [InlineData("HEAD~2")]
    [InlineData("master~1")]
    [InlineData("origin/master^")]
    [InlineData("refs/heads/master")]
    [InlineData("@{u}")]
    [InlineData("upstream/master")]
    [InlineData("abcd")]
    [InlineData("feature x")]
    public async Task A_planned_pull_request_takes_the_default_branch_from_the_change_baseAsync(string changeBase)
    {
        FakeReferenceReader reader = ReaderWithPullRequests(105);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(
            Text(S2Title, baseRef: null),
            reader,
            new FakeGitReader { DefaultBaseRef = "origin/master" },
            changeBase), Token);

        _ = Assert.Single(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Theory]
    [InlineData("origin/release/x")]
    [InlineData("release/x")]
    [InlineData("refs/heads/develop")]
    [InlineData("refs/remotes/origin/develop")]
    public async Task A_planned_pull_request_on_another_branch_is_an_advisory_that_names_the_change_baseAsync(string changeBase)
    {
        FakeReferenceReader reader = ReaderWithPullRequests(105);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(
            Text(S2Title, baseRef: null),
            reader,
            new FakeGitReader { DefaultBaseRef = "origin/master" },
            changeBase), Token);

        Assert.Empty(outcome.Findings);
        AdvisorySignal signal = Assert.Single(outcome.Advisory);
        Assert.Equal("closing-non-default", signal.Kind);
        Assert.Contains(changeBase, signal.Message, StringComparison.Ordinal);
        Assert.Empty(reader.Calls);
    }

    [Fact]
    public async Task A_default_branch_that_git_only_guessed_gives_no_advisory_for_a_pull_request_or_a_planned_oneAsync()
    {
        const string other = "develop";
        FakeReferenceReader reader = ReaderWithPullRequests(105);

        RuleOutcome opened = await new ClosingKeywordRule().CheckAsync(ContextOf(
            Text(S2Title, baseRef: other),
            reader,
            new FakeGitReader { DefaultBaseRef = "origin/master", DefaultBaseDeclared = false }), Token);
        RuleOutcome planned = await new ClosingKeywordRule().CheckAsync(ContextOf(
            Text(S2Title, baseRef: null),
            reader,
            new FakeGitReader { DefaultBaseRef = "origin/master", DefaultBaseDeclared = false },
            changeBase: "origin/" + other), Token);

        _ = Assert.Single(opened.Findings);
        Assert.Empty(opened.Advisory);
        _ = Assert.Single(planned.Findings);
        Assert.Empty(planned.Advisory);
    }

    [Fact]
    public async Task A_git_that_fails_naming_the_default_leaves_the_base_as_the_default_branchAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(105);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(
            Text(S2Title, baseRef: "develop"),
            reader,
            new FakeGitReader { DefaultBaseRefThrows = new InvalidOperationException("git broke") }), Token);

        _ = Assert.Single(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task A_cancelled_git_call_propagatesAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(105);

        _ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await new ClosingKeywordRule().CheckAsync(ContextOf(
            Text(S2Title, baseRef: "develop"),
            reader,
            new FakeGitReader { DefaultBaseRefThrows = new OperationCanceledException() }), Token));
    }

    [Fact]
    public async Task A_default_base_that_git_cannot_name_is_treated_as_the_default_branchAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(105);

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text(S2Title, baseRef: "develop"), reader, new FakeGitReader { DefaultBaseRef = null }), Token);

        _ = Assert.Single(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task Without_a_git_reader_the_base_is_treated_as_the_default_branchAsync()
    {
        FakeReferenceReader reader = ReaderWithPullRequests(105);
        GitChange change = new("feature/x", "origin/master", "base", "head", [], [], Text(S2Title, baseRef: "develop"));
        RunContext context = new(change, GatePoint.LocalCi, reader, GitHubAvailable: true, TestRepositoryRoot.None) { Git = null };

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(context, Token);

        _ = Assert.Single(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task When_GitHub_cannot_be_asked_the_outcome_carries_the_reason_and_no_findingsAsync()
    {
        FakeReferenceReader reader = new() { Fallback = GitHubAnswer<bool>.Unavailable("no network") };

        RuleOutcome outcome = await new ClosingKeywordRule().CheckAsync(ContextOf(Text(S2Title, "fixes #7"), reader), Token);

        Assert.Equal("no network", outcome.GitHubUnavailable);
        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
        _ = Assert.Single(reader.Calls);
    }
}
