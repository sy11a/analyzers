using Sy11a.Gate;
using Sy11a.Gate.Settings;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0107, a merge or fixup commit in a squash-only repository (0010 R-060, R-012): what fires, the fix and its grade by the
/// pushed state of the commit.
/// </summary>
public sealed class SquashOnlyRuleTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef01234567";
    private const string Other = "fedcba9876543210fedcba9876543210fedcba98";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The run over the commits with the settings (default: squash-only on), before the pull request is created.
    private static RunContext ContextOf(
        IReadOnlyList<GitCommit> commits,
        GateSettings? settings = null,
        string? branch = "feature/x",
        IGitReader? git = null)
    {
        GitChange change = new(branch, "origin/master", "base", "head", commits, [], PullRequest: null);
        return PreCreateContext.For(change, git, settings ?? GitSectionSettings.SquashOnly(value: true));
    }

    private static GitCommit Merge(string message = "Merge branch 'master' into feature/x") => new(Sha, ["p1", "p2"], message);

    private static GitCommit Plain(string message) => new(Sha, ["p1"], message);

    [Fact]
    public void The_rule_is_SYG0107_and_needs_the_commits()
    {
        SquashOnlyRule rule = new();

        Assert.Equal("SYG0107", rule.Info.Id);
        Assert.Equal(RuleInputs.Commits, rule.Needs);
    }

    [Fact]
    public async Task A_repository_that_is_not_squash_only_gives_no_finding_for_a_mergeAsync()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([Merge()], GitSectionSettings.SquashOnly(value: false), git: new FakeGitReader()), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task Without_the_setting_the_default_is_off_and_a_merge_gives_no_findingAsync()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([Merge()], GateSettings.Defaults(Sy11a.Git.Settings.GitSettings.Section), git: new FakeGitReader()), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task An_unpushed_merge_is_a_safe_rebase_onto_the_base_refAsync()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([Merge()], git: new FakeGitReader { CommitPushed = false }), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0107", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal(1, finding.StartLine);
        Assert.NotNull(finding.Details);
        Assert.Equal("commit:" + Sha, finding.Details.Subject);
        Assert.Equal("safe", finding.Details.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
        Assert.Equal("git rebase 'origin/master'", finding.Details.FixCommand);
        Assert.Equal("0123456 is a merge commit: rebase the branch onto origin/master instead of merging", finding.Message);
    }

    [Fact]
    public async Task A_pushed_merge_needs_the_operator_on_a_shared_refAsync()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([Merge()], git: new FakeGitReader { CommitPushed = true }), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
        Assert.Equal("git rebase 'origin/master'", finding.Details.FixCommand);
    }

    [Fact]
    public async Task Without_a_git_reader_the_commit_counts_as_pushedAsync()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([Merge()], git: null), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
    }

    [Fact]
    public async Task A_pushed_check_that_throws_counts_as_pushedAsync()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([Merge()], git: new FakeGitReader { PushedCheckFails = true }), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
    }

    [Theory]
    [InlineData("fixup!")]
    [InlineData("squash!")]
    [InlineData("amend!")]
    public async Task A_fixup_subject_is_a_finding_with_an_autosquash_rebase_onto_the_base_shaAsync(string prefix)
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([Plain(prefix + " feat: x")], git: new FakeGitReader { CommitPushed = false }), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("commit:" + Sha, finding.Details!.Subject);
        Assert.Equal(1, finding.StartLine);
        Assert.Equal("safe", finding.Details.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
        Assert.Equal("GIT_SEQUENCE_EDITOR=: git rebase -i --autosquash 'origin/master'", finding.Details.FixCommand);
        Assert.Equal($"0123456 is a {prefix} commit: fold it into its target with an autosquash rebase", finding.Message);
    }

    [Fact]
    public async Task A_pushed_fixup_needs_the_operator_on_a_shared_refAsync()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([Plain("fixup! feat: x")], git: new FakeGitReader { CommitPushed = true }), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
    }

    [Fact]
    public async Task A_fixup_subject_with_a_carriage_return_and_a_body_still_firesAsync()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([Plain("fixup! feat: x\r\n\r\nbody")], git: new FakeGitReader()), Token);

        _ = Assert.Single(outcome.Findings);
    }

    [Theory]
    [InlineData("fixup feat: x")]
    [InlineData(" fixup! feat: x")]
    [InlineData("feat: x\nfixup! y")]
    [InlineData("Fixup! feat: x")]
    [InlineData("feat: x")]
    public async Task A_subject_that_is_no_fixup_gives_no_findingAsync(string message)
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([Plain(message)], git: new FakeGitReader()), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_merge_whose_subject_starts_with_fixup_is_one_finding_the_merge_oneAsync()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([Merge("fixup! feat: x")], git: new FakeGitReader()), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Contains("is a merge commit", finding.Message, StringComparison.Ordinal);
        Assert.Equal("git rebase 'origin/master'", finding.Details!.FixCommand);
    }

    private static GitCommit At(string sha, string message, params string[] parents) => new(sha, parents, message);

    private const string Autosquash = "GIT_SEQUENCE_EDITOR=: git rebase -i --autosquash 'origin/master'";

    [Fact]
    public async Task A_range_with_a_merge_and_a_fixup_gives_both_findings_the_same_autosquash_commandAsync()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf(
            [At(Other, "feat: a", "p0"), At(Sha, "Merge", "p1", "p2"), At("c".PadRight(40, 'c'), "fixup! feat: a", "p3")],
            git: new FakeGitReader()), Token);

        Assert.Equal(2, outcome.Findings.Count);
        Assert.All(outcome.Findings, static finding => Assert.Equal(Autosquash, finding.Details!.FixCommand));
        Assert.Contains("is a merge commit", outcome.Findings[0].Message, StringComparison.Ordinal);
        Assert.Contains("is a fixup! commit", outcome.Findings[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_merge_only_range_keeps_the_plain_rebase_commandAsync()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([At(Other, "feat: a", "p0"), Merge()], git: new FakeGitReader()), Token);

        Assert.Equal("git rebase 'origin/master'", Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Fact]
    public async Task A_fixup_subject_on_a_merge_does_not_make_the_range_a_fixup_rangeAsync()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([Merge("fixup! x")], git: new FakeGitReader()), Token);

        Assert.Equal("git rebase 'origin/master'", Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Fact]
    public async Task An_earlier_pushed_commit_makes_the_fix_of_an_unpushed_merge_the_operators_Async()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf(
            [At(Other, "feat: a", "p0"), Merge()],
            git: new FakeGitReader { PushedShas = [Other] }), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
    }

    [Fact]
    public async Task A_pushed_fixup_target_makes_the_fix_of_an_unpushed_fixup_the_operators_Async()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf(
            [At(Other, "feat: a", "p0"), Plain("fixup! feat: a")],
            git: new FakeGitReader { PushedShas = [Other] }), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("needs-operator", finding.Details!.FixSafety);
        Assert.True(finding.Details.FixSharedRef);
    }

    [Fact]
    public async Task A_pushed_commit_after_the_findings_commit_also_makes_every_fix_the_operators_Async()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf(
            [Merge(), At(Other, "feat: a", "p0")],
            git: new FakeGitReader { PushedShas = [Other] }), Token);

        Assert.Equal("needs-operator", Assert.Single(outcome.Findings).Details!.FixSafety);
    }

    [Fact]
    public async Task A_range_with_no_pushed_commit_is_safe_for_every_findingAsync()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf(
            [At(Other, "feat: a", "p0"), Merge(), At("c".PadRight(40, 'c'), "fixup! feat: a", "p3")],
            git: new FakeGitReader { PushedShas = [] }), Token);

        Assert.All(outcome.Findings, static finding =>
        {
            Assert.Equal("safe", finding.Details!.FixSafety);
            Assert.False(finding.Details.FixSharedRef);
        });
    }

    [Fact]
    public async Task The_pushed_state_is_read_once_per_run_and_not_once_per_findingAsync()
    {
        FakeGitReader git = new() { PushedShas = [] };

        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf(
            [At(Other, "feat: a", "p0"), Merge(), At("c".PadRight(40, 'c'), "fixup! feat: a", "p3")],
            git: git), Token);

        Assert.Equal(2, outcome.Findings.Count);
        Assert.Equal(3, git.PushedAsked.Count);
        Assert.Equal(3, git.PushedAsked.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task The_walk_stops_at_the_first_pushed_commitAsync()
    {
        FakeGitReader git = new() { PushedShas = [Other] };

        _ = await new SquashOnlyRule().CheckAsync(ContextOf([At(Other, "feat: a", "p0"), Merge(), Plain("fixup! x")], git: git), Token);

        Assert.Equal([Other], git.PushedAsked);
    }

    [Fact]
    public async Task A_range_with_no_merge_and_no_fixup_asks_git_nothingAsync()
    {
        FakeGitReader git = new() { CommitPushed = true };

        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([At(Other, "feat: a", "p0"), Plain("feat: b")], git: git), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(git.PushedAsked);
    }

    [Fact]
    public async Task A_squash_off_repository_asks_git_nothingAsync()
    {
        FakeGitReader git = new();

        _ = await new SquashOnlyRule().CheckAsync(ContextOf([Merge()], GitSectionSettings.SquashOnly(value: false), git: git), Token);

        Assert.Empty(git.PushedAsked);
    }

    [Fact]
    public async Task A_root_commit_without_parents_gives_no_findingAsync()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([new GitCommit(Sha, [], "feat: root")], git: new FakeGitReader()), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_bot_branch_still_firesAsync()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([Merge()], branch: "release-please--branches--master", git: new FakeGitReader()), Token);

        _ = Assert.Single(outcome.Findings);
    }

    [Fact]
    public async Task Each_bad_commit_is_its_own_finding_and_a_clean_one_is_skippedAsync()
    {
        GitCommit clean = new(Other, ["p1"], "feat: clean");

        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([Merge(), clean, new GitCommit("c".PadRight(40, 'c'), ["p1"], "squash! x")], git: new FakeGitReader()), Token);

        Assert.Equal(2, outcome.Findings.Count);
        Assert.DoesNotContain(outcome.Findings, finding => finding.Details!.Subject == "commit:" + Other);
    }

    [Fact]
    public async Task A_short_hash_is_named_whole_in_the_messageAsync()
    {
        RuleOutcome outcome = await new SquashOnlyRule().CheckAsync(ContextOf([new GitCommit("abc", ["p1", "p2"], "Merge")], git: new FakeGitReader()), Token);

        Assert.StartsWith("abc is a merge commit", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }
}
