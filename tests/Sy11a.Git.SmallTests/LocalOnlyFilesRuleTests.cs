using Sy11a.Gate;
using Sy11a.Gate.Settings;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0110, a local-only file tracked at the head (0010 R-063): the whole head tree is read, the globs are anchored at the root.
/// </summary>
public sealed class LocalOnlyFilesRuleTests
{
    private const string Handoff = "docs/handoff/next-session.md";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The run over the changed paths with the settings, before the pull request is created.
    private static RunContext ContextOf(
        GateSettings settings,
        FakeGitReader? git,
        IReadOnlyList<ChangedPath>? changed = null,
        string? branch = "feature/x")
    {
        GitChange change = new(branch, "origin/master", "base", "head", [], changed ?? [], PullRequest: null);
        return PreCreateContext.For(change, git, settings);
    }

    [Fact]
    public void The_rule_is_SYG0110_and_needs_the_diff()
    {
        LocalOnlyFilesRule rule = new();

        Assert.Equal("SYG0110", rule.Info.Id);
        Assert.Equal(RuleInputs.Diff, rule.Needs);
    }

    [Fact]
    public async Task An_empty_list_reads_no_git_and_gives_no_findingAsync()
    {
        FakeGitReader git = new() { HeadFiles = [Handoff] };

        RuleOutcome outcome = await new LocalOnlyFilesRule().CheckAsync(ContextOf(GitSectionSettings.LocalOnly(), git), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(git.Reads);
    }

    [Fact]
    public async Task A_tracked_file_that_a_glob_names_is_a_safe_path_findingAsync()
    {
        FakeGitReader git = new() { HeadFiles = ["README.md", Handoff] };

        RuleOutcome outcome = await new LocalOnlyFilesRule().CheckAsync(ContextOf(GitSectionSettings.LocalOnly(Handoff), git), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0110", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal(Handoff, finding.Path);
        Assert.Equal(1, finding.StartLine);
        Assert.NotNull(finding.Details);
        Assert.Equal(Handoff, finding.Details.Subject);
        Assert.Equal("safe", finding.Details.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
        Assert.Contains("git rm --cached -- 'docs/handoff/next-session.md'", finding.Details.FixCommand, StringComparison.Ordinal);
        Assert.Contains("git commit -m 'chore: untrack docs/handoff/next-session.md'", finding.Details.FixCommand, StringComparison.Ordinal);
        Assert.Contains("the file stays on disk", finding.Message, StringComparison.Ordinal);
        Assert.Contains(Handoff, finding.Message, StringComparison.Ordinal);
        Assert.Equal(["list:head"], git.Reads);
    }

    [Fact]
    public async Task A_single_star_matches_one_directory_level_onlyAsync()
    {
        FakeGitReader git = new() { HeadFiles = [".lean-worker/profiles.json", ".lean-worker/sub/a.json"] };

        RuleOutcome outcome = await new LocalOnlyFilesRule().CheckAsync(ContextOf(GitSectionSettings.LocalOnly(".lean-worker/*.json"), git), Token);

        Assert.Equal(".lean-worker/profiles.json", Assert.Single(outcome.Findings).Path);
    }

    [Theory]
    [InlineData("./x")]
    [InlineData("/x")]
    [InlineData("x")]
    public async Task A_glob_with_a_root_prefix_names_the_repository_relative_pathAsync(string glob)
    {
        RuleOutcome outcome = await new LocalOnlyFilesRule().CheckAsync(ContextOf(GitSectionSettings.LocalOnly(glob), new FakeGitReader { HeadFiles = ["x", "sub/x"] }), Token);

        Assert.Equal("x", Assert.Single(outcome.Findings).Path);
    }

    [Fact]
    public async Task A_file_the_range_deleted_is_not_at_the_head_and_gives_no_findingAsync()
    {
        RuleOutcome outcome = await new LocalOnlyFilesRule().CheckAsync(ContextOf(
            GitSectionSettings.LocalOnly(Handoff),
            new FakeGitReader { HeadFiles = ["README.md"] },
            [new ChangedPath(Handoff, 'D')]), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_tracked_file_the_range_did_not_touch_still_firesAsync()
    {
        RuleOutcome outcome = await new LocalOnlyFilesRule().CheckAsync(ContextOf(
            GitSectionSettings.LocalOnly(Handoff),
            new FakeGitReader { HeadFiles = [Handoff] },
            [new ChangedPath("src/a.cs", 'M')]), Token);

        _ = Assert.Single(outcome.Findings);
    }

    [Fact]
    public async Task Each_matching_file_is_a_finding_in_tree_orderAsync()
    {
        RuleOutcome outcome = await new LocalOnlyFilesRule().CheckAsync(ContextOf(
            GitSectionSettings.LocalOnly("a/*.txt", "b.txt"),
            new FakeGitReader { HeadFiles = ["a/2.txt", "b.txt", "c.txt", "a/1.txt"] }), Token);

        Assert.Equal<string>(["a/2.txt", "b.txt", "a/1.txt"], outcome.Findings.Select(static finding => finding.Path), StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_git_that_cannot_list_the_tree_is_SYG_GIT_and_a_problemAsync()
    {
        RuleOutcome outcome = await new LocalOnlyFilesRule().CheckAsync(ContextOf(GitSectionSettings.LocalOnly(Handoff), new FakeGitReader { ListFailsWith = "bad tree" }), Token);

        Assert.Empty(outcome.Findings);
        Assert.NotNull(outcome.Problem);
        Assert.Equal(GitChangeLoader.GitProblemId, outcome.Problem.Id);
        Assert.Contains("SYG0110 could not read the repository: bad tree", outcome.Problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_git_reader_the_rule_is_cleanAsync()
    {
        RuleOutcome outcome = await new LocalOnlyFilesRule().CheckAsync(ContextOf(GitSectionSettings.LocalOnly(Handoff), git: null), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_bot_branch_still_firesAsync()
    {
        RuleOutcome outcome = await new LocalOnlyFilesRule().CheckAsync(ContextOf(
            GitSectionSettings.LocalOnly(Handoff),
            new FakeGitReader { HeadFiles = [Handoff] },
            branch: "dependabot/nuget/x"), Token);

        _ = Assert.Single(outcome.Findings);
    }

    [Fact]
    public async Task A_path_with_a_space_and_a_quote_is_quoted_in_the_fixAsync()
    {
        const string Path = "my dir/it's.txt";

        RuleOutcome outcome = await new LocalOnlyFilesRule().CheckAsync(ContextOf(GitSectionSettings.LocalOnly("my dir/*.txt"), new FakeGitReader { HeadFiles = [Path] }), Token);

        string fix = Assert.Single(outcome.Findings).Details!.FixCommand!;
        Assert.Contains("git rm --cached -- " + ShellQuote.Quote(Path), fix, StringComparison.Ordinal);
        Assert.Contains(ShellQuote.Quote("chore: untrack " + Path), fix, StringComparison.Ordinal);
        Assert.DoesNotContain("-- my dir", fix, StringComparison.Ordinal);
    }
}
