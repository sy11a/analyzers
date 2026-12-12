using Sy11a.Gate;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The rule runner (0010 R-010, R-011): which rules it skips and why, what a missing GitHub means at each point, and the
/// order of what it reports.
/// </summary>
public sealed class RuleRunnerTests
{
    private static readonly PullRequestText _text = new(7, "feat: x", "body", "master", "feature/x", "OPEN");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static GitChange Change(PullRequestText? pullRequest)
        => new("feature/x", "origin/master", "base", "head", [], [], pullRequest);

    private static RunContext Context(
        GatePoint point,
        PullRequestText? pullRequest = null,
        bool gitHubAvailable = true,
        string? reason = null)
    {
        RunContext context = new(
            Change(pullRequest),
            point,
            new FakeGitHubReader(GitHubAnswer<PullRequestText>.NotFound),
            gitHubAvailable,
            TestRepositoryRoot.None);
        return reason is null ? context : context with { GitHubUnavailableReason = reason };
    }

    private static Finding FindingOf(string ruleId)
        => new(ruleId, "error", "message of " + ruleId, "(none)", StartLine: 0, StartColumn: 0, EndLine: 0, EndColumn: 0, Projects: [], TargetFrameworks: []);

    private static AdvisorySignal SignalOf(string kind) => new(kind, Path: null, Line: 0, "signal " + kind, Detail: null);

    [Fact]
    public async Task No_rules_give_a_clean_resultAsync()
    {
        RunResult result = await RuleRunner.RunAsync([], Context(GatePoint.LocalCi), Token);

        Assert.Empty(result.Findings);
        Assert.Empty(result.Advisory);
        Assert.Empty(result.NotChecked);
        Assert.Null(result.Problem);
    }

    [Fact]
    public async Task A_rule_that_needs_pull_request_text_is_not_checked_when_the_run_has_noneAsync()
    {
        FakeRule rule = new("SYG9001", RuleInputs.PullRequestText);

        RunResult result = await RuleRunner.RunAsync([rule], Context(GatePoint.LocalCi, pullRequest: null), Token);

        NotCheckedRule skipped = Assert.Single(result.NotChecked);
        Assert.Equal("SYG9001", skipped.RuleId);
        Assert.Equal(RuleRunner.NoPullRequestTextReason, skipped.Reason);
        Assert.Equal(0, rule.Runs);
        Assert.Null(result.Problem);
    }

    [Fact]
    public async Task A_rule_that_needs_pull_request_text_runs_when_the_run_has_itAsync()
    {
        FakeRule rule = new("SYG9001", RuleInputs.PullRequestText) { Findings = [FindingOf("SYG9001")] };

        RunResult result = await RuleRunner.RunAsync([rule], Context(GatePoint.LocalCi, _text), Token);

        Assert.Equal(1, rule.Runs);
        Assert.Equal("SYG9001", Assert.Single(result.Findings).RuleId);
        Assert.Empty(result.NotChecked);
    }

    [Fact]
    public async Task The_reason_of_github_is_the_reason_when_the_pull_request_text_is_missing_because_github_was_unavailableAsync()
    {
        FakeRule rule = new("SYG9001", RuleInputs.PullRequestText);

        RunResult result = await RuleRunner.RunAsync(
            [rule],
            Context(GatePoint.PrePush, pullRequest: null, gitHubAvailable: false, reason: "offline"),
            Token);

        NotCheckedRule skipped = Assert.Single(result.NotChecked);
        Assert.Equal("offline", skipped.Reason);
        Assert.Null(result.Problem);
    }

    [Fact]
    public async Task The_reason_of_github_is_the_reason_when_the_branch_is_missing_because_github_was_unavailableAsync()
    {
        FakeRule rule = new("SYG9001", RuleInputs.Branch);
        RunContext context = Context(GatePoint.PrePush, gitHubAvailable: false, reason: "offline");
        context = context with { Change = context.Change with { Branch = null } };

        RunResult result = await RuleRunner.RunAsync([rule], context, Token);

        Assert.Equal("offline", Assert.Single(result.NotChecked).Reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_rule_whose_git_read_fails_ends_the_run_with_a_git_problem_and_the_other_rules_go_onAsync(bool refused)
    {
        Exception error = refused
            ? new GitCommandRefusedException("git push is not an allowed command")
            : new GitReadException("git log failed (exit 128): fatal", new InvalidOperationException("inner"));
        FakeRule failing = new("SYG9040", RuleInputs.None) { Throws = error };
        FakeRule other = new("SYG9041", RuleInputs.None) { Findings = [FindingOf("SYG9041")] };

        RunResult result = await RuleRunner.RunAsync([failing, other], Context(GatePoint.LocalCi), Token);

        Assert.Equal("SYG-GIT", result.Problem?.Id);
        Assert.Contains("SYG9040 could not read the repository", result.Problem?.Message, StringComparison.Ordinal);
        Assert.Contains(error.Message, result.Problem?.Message, StringComparison.Ordinal);
        Assert.Equal("SYG9041", Assert.Single(result.Findings).RuleId);
    }

    [Fact]
    public async Task An_exception_that_is_no_git_failure_is_not_swallowed_by_the_runnerAsync()
    {
        FakeRule failing = new("SYG9042", RuleInputs.None) { Throws = new FormatException("a bug") };

        _ = await Assert.ThrowsAsync<FormatException>(
            async () => await RuleRunner.RunAsync([failing], Context(GatePoint.LocalCi), Token));
    }

    [Theory]
    [InlineData("PrePush")]
    [InlineData("PreCreate")]
    public async Task A_rule_that_needs_github_is_not_checked_when_github_is_unavailable_before_the_pull_request_existsAsync(string pointName)
    {
        GatePoint point = Enum.Parse<GatePoint>(pointName);
        FakeRule rule = new("SYG9002", RuleInputs.GitHub);

        RunResult result = await RuleRunner.RunAsync([rule], Context(point, gitHubAvailable: false, reason: "offline"), Token);

        NotCheckedRule skipped = Assert.Single(result.NotChecked);
        Assert.Equal("SYG9002", skipped.RuleId);
        Assert.Equal("offline", skipped.Reason);
        Assert.Null(result.Problem);
        Assert.Equal(0, rule.Runs);
    }

    [Theory]
    [InlineData("LocalCi")]
    [InlineData("Merge")]
    public async Task A_rule_that_needs_github_ends_the_run_with_SYG_GH_when_github_is_unavailable_at_local_ci_and_mergeAsync(string pointName)
    {
        GatePoint point = Enum.Parse<GatePoint>(pointName);
        FakeRule rule = new("SYG9002", RuleInputs.GitHub);

        RunResult result = await RuleRunner.RunAsync([rule], Context(point, gitHubAvailable: false, reason: "offline"), Token);

        Assert.NotNull(result.Problem);
        Assert.Equal("SYG-GH", result.Problem.Id);
        Assert.Equal("offline", result.Problem.Message);
        Assert.Equal(0, rule.Runs);
    }

    [Fact]
    public async Task Other_rules_findings_stay_when_github_is_unavailable_at_local_ciAsync()
    {
        FakeRule before = new("SYG9003", RuleInputs.Commits) { Findings = [FindingOf("SYG9003")] };
        FakeRule needsGitHub = new("SYG9004", RuleInputs.GitHub);
        FakeRule after = new("SYG9005", RuleInputs.Diff) { Findings = [FindingOf("SYG9005")] };

        RunResult result = await RuleRunner.RunAsync(
            [before, needsGitHub, after],
            Context(GatePoint.LocalCi, gitHubAvailable: false),
            Token);

        Assert.Equal(["SYG9003", "SYG9005"], Ids(result.Findings, f => f.RuleId));
        Assert.Equal("SYG-GH", result.Problem?.Id);
        Assert.Equal(RunContext.DefaultGitHubReason, result.Problem?.Message);
    }

    [Fact]
    public async Task A_rule_that_finds_github_unavailable_while_it_runs_counts_as_not_checked_and_drops_its_findingsAsync()
    {
        FakeRule rule = new("SYG9006", RuleInputs.Commits)
        {
            Findings = [FindingOf("SYG9006")],
            Advisory = [SignalOf("k")],
            GitHubUnavailable = "rate limited",
        };

        RunResult result = await RuleRunner.RunAsync([rule], Context(GatePoint.PrePush), Token);

        Assert.Empty(result.Findings);
        Assert.Empty(result.Advisory);
        NotCheckedRule skipped = Assert.Single(result.NotChecked);
        Assert.Equal("rate limited", skipped.Reason);
        Assert.Null(result.Problem);
    }

    [Fact]
    public async Task A_rule_that_finds_github_unavailable_while_it_runs_ends_the_run_at_mergeAsync()
    {
        FakeRule rule = new("SYG9006", RuleInputs.Commits) { GitHubUnavailable = "rate limited" };

        RunResult result = await RuleRunner.RunAsync([rule], Context(GatePoint.Merge), Token);

        Assert.Equal("SYG-GH", result.Problem?.Id);
        Assert.Equal("rate limited", result.Problem?.Message);
    }

    [Fact]
    public async Task The_first_problem_wins_when_several_rules_need_githubAsync()
    {
        FakeRule first = new("SYG9007", RuleInputs.GitHub);
        FakeRule second = new("SYG9008", RuleInputs.GitHub);

        RunResult result = await RuleRunner.RunAsync(
            [first, second],
            Context(GatePoint.LocalCi, gitHubAvailable: false, reason: "offline"),
            Token);

        Assert.Equal("SYG-GH", result.Problem?.Id);
        Assert.Equal("offline", result.Problem?.Message);
    }

    [Fact]
    public async Task A_problem_of_a_rule_ends_the_run_and_the_first_problem_winsAsync()
    {
        FakeRule first = new("SYG9030", RuleInputs.None) { Problem = new ToolProblem("SYG-PARSE", "first") };
        FakeRule second = new("SYG9031", RuleInputs.None) { Problem = new ToolProblem("SYG-OTHER", "second"), Findings = [FindingOf("SYG9031")] };

        RunResult result = await RuleRunner.RunAsync([first, second], Context(GatePoint.LocalCi), Token);

        Assert.NotNull(result.Problem);
        Assert.Equal("SYG-PARSE", result.Problem.Id);
        Assert.Equal("first", result.Problem.Message);
    }

    [Fact]
    public async Task Findings_and_signals_follow_the_order_of_the_rulesAsync()
    {
        FakeRule a = new("SYG9010", RuleInputs.None)
        {
            Findings = [FindingOf("SYG9010"), FindingOf("SYG9010")],
            Advisory = [SignalOf("a1"), SignalOf("a2")],
        };
        FakeRule b = new("SYG9011", RuleInputs.None) { Findings = [FindingOf("SYG9011")], Advisory = [SignalOf("b1")] };
        FakeRule c = new("SYG9012", RuleInputs.None) { Findings = [FindingOf("SYG9012")] };

        RunResult result = await RuleRunner.RunAsync([a, b, c], Context(GatePoint.LocalCi), Token);

        Assert.Equal(["SYG9010", "SYG9010", "SYG9011", "SYG9012"], Ids(result.Findings, f => f.RuleId));
        Assert.Equal(["a1", "a2", "b1"], Ids(result.Advisory, s => s.Kind));
        Assert.Empty(result.NotChecked);
        Assert.Null(result.Problem);
    }

    [Fact]
    public async Task A_skipped_rule_does_not_disturb_the_order_of_the_othersAsync()
    {
        FakeRule first = new("SYG9020", RuleInputs.None) { Findings = [FindingOf("SYG9020")] };
        FakeRule skipped = new("SYG9021", RuleInputs.PullRequestText);
        FakeRule last = new("SYG9022", RuleInputs.None) { Findings = [FindingOf("SYG9022")] };

        RunResult result = await RuleRunner.RunAsync([first, skipped, last], Context(GatePoint.PrePush), Token);

        Assert.Equal(["SYG9020", "SYG9022"], Ids(result.Findings, f => f.RuleId));
        Assert.Equal("SYG9021", Assert.Single(result.NotChecked).RuleId);
    }

    private static string[] Ids<T>(IReadOnlyList<T> items, Func<T, string> select) => [.. items.Select(select)];

    private sealed class FakeRule(string id, RuleInputs needs) : IGitRule
    {
        public RuleInfo Info { get; } = new(id, "title of " + id, FullDescription: null, HelpUri: null, Why: null, Do: null, Not: null);

        public RuleInputs Needs { get; } = needs;

        public IReadOnlyList<Finding> Findings { get; init; } = [];

        public IReadOnlyList<AdvisorySignal> Advisory { get; init; } = [];

        public string? GitHubUnavailable { get; init; }

        public ToolProblem? Problem { get; init; }

        public Exception? Throws { get; init; }

        public int Runs { get; private set; }

        public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
        {
            Runs++;
            if (Throws is not null)
            {
                throw Throws;
            }

            return Task.FromResult(new RuleOutcome(Findings, Advisory, GitHubUnavailable, Problem));
        }
    }
}
