using Sy11a.Git.Inputs;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The loader of the change under check (0010 R-001, R-011): where the base comes from, and which problem each failure is.
/// </summary>
public sealed class GitChangeLoaderTests
{
    private static readonly PullRequestText _pullRequest = new(7, "feat: x", "body", "release", "feature/x", "OPEN");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static GitChangeRequest Request(
        string? baseRef = null,
        int? pullRequest = null,
        string? title = null,
        string? bodyText = null,
        bool gitHubRequired = false,
        string? branch = null)
        => new(baseRef, "HEAD", branch, title, bodyText, pullRequest, gitHubRequired);

    private static FakeGitHubReader GitHub(GitHubAnswer<PullRequestText>? answer = null)
        => new(answer ?? GitHubAnswer<PullRequestText>.Found(_pullRequest));

    [Fact]
    public async Task The_base_comes_from_the_base_optionAsync()
    {
        FakeGitReader git = new();

        GitChangeLoad load = await GitChangeLoader.LoadAsync(Request(baseRef: "origin/dev", pullRequest: 7), git, GitHub(), Token);

        Assert.Null(load.Problem);
        Assert.Equal("origin/dev", load.LoadedChange.BaseRef);
        Assert.Equal(["origin/dev"], git.MergeBaseRefs);
    }

    [Fact]
    public async Task The_base_comes_from_the_pull_request_when_no_option_names_itAsync()
    {
        FakeGitReader git = new();

        GitChangeLoad load = await GitChangeLoader.LoadAsync(Request(pullRequest: 7), git, GitHub(), Token);

        Assert.Null(load.Problem);
        Assert.Equal("origin/release", load.LoadedChange.BaseRef);
        Assert.Equal(_pullRequest, load.LoadedChange.PullRequest);
    }

    [Fact]
    public async Task The_base_comes_from_the_default_when_nothing_else_names_itAsync()
    {
        FakeGitReader git = new() { DefaultBaseRef = "origin/main" };

        GitChangeLoad load = await GitChangeLoader.LoadAsync(Request(), git, GitHub(), Token);

        Assert.Null(load.Problem);
        Assert.Equal("origin/main", load.LoadedChange.BaseRef);
        Assert.Equal("merge-base:origin/main", load.LoadedChange.BaseSha);
        Assert.Equal("sha:HEAD", load.LoadedChange.HeadSha);
    }

    [Fact]
    public async Task No_base_at_all_is_SYG_BASEAsync()
    {
        FakeGitReader git = new() { DefaultBaseRef = null };

        GitChangeLoad load = await GitChangeLoader.LoadAsync(Request(), git, GitHub(), Token);

        Assert.Null(load.Change);
        Assert.NotNull(load.Problem);
        Assert.Equal("SYG-BASE", load.Problem.Id);
    }

    [Fact]
    public async Task A_pull_request_that_is_not_found_is_SYG_PRAsync()
    {
        GitChangeLoad load = await GitChangeLoader.LoadAsync(
            Request(pullRequest: 99),
            new FakeGitReader(),
            GitHub(GitHubAnswer<PullRequestText>.NotFound),
            Token);

        Assert.Null(load.Change);
        Assert.NotNull(load.Problem);
        Assert.Equal("SYG-PR", load.Problem.Id);
        Assert.Contains("99", load.Problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pull_request_that_is_not_found_is_SYG_PR_even_when_github_is_not_requiredAsync()
    {
        GitChangeLoad load = await GitChangeLoader.LoadAsync(
            Request(pullRequest: 99, gitHubRequired: false),
            new FakeGitReader(),
            GitHub(GitHubAnswer<PullRequestText>.NotFound),
            Token);

        Assert.Equal("SYG-PR", load.Problem?.Id);
    }

    [Fact]
    public async Task An_unavailable_github_that_is_required_is_SYG_GH_with_its_reasonAsync()
    {
        GitChangeLoad load = await GitChangeLoader.LoadAsync(
            Request(pullRequest: 7, gitHubRequired: true),
            new FakeGitReader(),
            GitHub(GitHubAnswer<PullRequestText>.Unavailable("offline")),
            Token);

        Assert.Null(load.Change);
        Assert.NotNull(load.Problem);
        Assert.Equal("SYG-GH", load.Problem.Id);
        Assert.Equal("offline", load.Problem.Message);
    }

    [Fact]
    public async Task An_unavailable_github_that_is_not_required_loads_the_change_without_pull_request_textAsync()
    {
        GitChangeLoad load = await GitChangeLoader.LoadAsync(
            Request(pullRequest: 7, gitHubRequired: false),
            new FakeGitReader(),
            GitHub(GitHubAnswer<PullRequestText>.Unavailable("offline")),
            Token);

        Assert.Null(load.Problem);
        Assert.Null(load.LoadedChange.PullRequest);
        Assert.Equal("offline", load.GitHubUnavailable);
    }

    [Fact]
    public async Task The_title_and_the_body_become_the_planned_pull_request_textAsync()
    {
        FakeGitHubReader gitHub = GitHub();

        GitChangeLoad load = await GitChangeLoader.LoadAsync(
            Request(title: "feat: planned", bodyText: "the body", branch: "feature/planned"),
            new FakeGitReader(),
            gitHub,
            Token);

        Assert.Null(load.Problem);
        PullRequestText text = Assert.IsType<PullRequestText>(load.LoadedChange.PullRequest);
        Assert.Null(text.Number);
        Assert.Equal("feat: planned", text.Title);
        Assert.Equal("the body", text.Body);
        Assert.Equal("feature/planned", text.HeadRef);
        Assert.Null(load.GitHubUnavailable);
        Assert.Empty(gitHub.Reads);
    }

    [Fact]
    public async Task A_title_alone_is_planned_text_with_an_empty_bodyAsync()
    {
        GitChangeLoad load = await GitChangeLoader.LoadAsync(Request(title: "feat: t"), new FakeGitReader(), GitHub(), Token);

        PullRequestText text = Assert.IsType<PullRequestText>(load.LoadedChange.PullRequest);
        Assert.Equal(string.Empty, text.Body);
    }

    [Fact]
    public async Task No_pull_request_and_no_title_gives_no_pull_request_textAsync()
    {
        GitChangeLoad load = await GitChangeLoader.LoadAsync(Request(), new FakeGitReader(), GitHub(), Token);

        Assert.Null(load.LoadedChange.PullRequest);
    }

    [Fact]
    public async Task A_git_command_the_guard_refuses_is_SYG_GIT_and_does_not_throwAsync()
    {
        GitChangeLoad load = await GitChangeLoader.LoadAsync(
            Request(),
            new FakeGitReader { RefuseWith = "git rev-parse --output=f is not an allowed option" },
            GitHub(),
            Token);

        Assert.Null(load.Change);
        Assert.NotNull(load.Problem);
        Assert.Equal("SYG-GIT", load.Problem.Id);
        Assert.Contains("not an allowed option", load.Problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_git_that_fails_is_SYG_GITAsync()
    {
        GitChangeLoad load = await GitChangeLoader.LoadAsync(
            Request(),
            new FakeGitReader { FailWith = "git rev-parse failed (exit 128): bad revision" },
            GitHub(),
            Token);

        Assert.Null(load.Change);
        Assert.NotNull(load.Problem);
        Assert.Equal("SYG-GIT", load.Problem.Id);
        Assert.Contains("bad revision", load.Problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_branch_comes_from_the_option_else_from_gitAsync()
    {
        GitChangeLoad named = await GitChangeLoader.LoadAsync(Request(branch: "fix/named"), new FakeGitReader(), GitHub(), Token);
        GitChangeLoad current = await GitChangeLoader.LoadAsync(Request(), new FakeGitReader { Branch = "feature/current" }, GitHub(), Token);
        GitChangeLoad detached = await GitChangeLoader.LoadAsync(Request(), new FakeGitReader { Branch = null }, GitHub(), Token);

        Assert.Equal("fix/named", named.LoadedChange.Branch);
        Assert.Equal("feature/current", current.LoadedChange.Branch);
        Assert.Null(detached.LoadedChange.Branch);
    }

    [Fact]
    public async Task The_commits_and_the_paths_are_carried_into_the_changeAsync()
    {
        GitCommit commit = new("abc", ["def"], "feat: x");
        ChangedPath path = new("src/a.cs", 'M');

        GitChangeLoad load = await GitChangeLoader.LoadAsync(
            Request(),
            new FakeGitReader { Commits = [commit], Paths = [path] },
            GitHub(),
            Token);

        Assert.Equal([commit], load.LoadedChange.Commits);
        Assert.Equal([path], load.LoadedChange.ChangedPaths);
    }

    [Fact]
    public async Task With_a_pull_request_on_a_detached_head_the_branch_is_the_pull_request_headAsync()
    {
        FakeGitReader git = new() { Branch = null };

        GitChangeLoad load = await GitChangeLoader.LoadAsync(Request(pullRequest: 7), git, GitHub(), Token);

        Assert.Null(load.Problem);
        Assert.Equal("feature/x", load.LoadedChange.Branch);
    }

    [Fact]
    public async Task With_a_pull_request_from_a_master_checkout_the_branch_is_the_pull_request_headAsync()
    {
        FakeGitReader git = new() { Branch = "master" };
        PullRequestText text = new(7, "feat: x", "body", "master", "feat/x", "OPEN");

        GitChangeLoad load = await GitChangeLoader.LoadAsync(Request(pullRequest: 7), git, GitHub(GitHubAnswer<PullRequestText>.Found(text)), Token);

        Assert.Null(load.Problem);
        Assert.Equal("feat/x", load.LoadedChange.Branch);
    }

    [Fact]
    public async Task The_branch_option_overrides_the_checkout_and_the_pull_request_headAsync()
    {
        FakeGitReader git = new() { Branch = "master" };

        GitChangeLoad load = await GitChangeLoader.LoadAsync(Request(pullRequest: 7, branch: "fix/named"), git, GitHub(), Token);

        Assert.Null(load.Problem);
        Assert.Equal("fix/named", load.LoadedChange.Branch);
    }

    [Fact]
    public async Task Without_a_pull_request_the_branch_is_the_checkoutAsync()
    {
        FakeGitReader git = new() { Branch = "feat/local" };

        GitChangeLoad load = await GitChangeLoader.LoadAsync(Request(), git, GitHub(), Token);

        Assert.Equal("feat/local", load.LoadedChange.Branch);
    }

    [Fact]
    public async Task Without_a_pull_request_and_a_branch_option_a_detached_head_has_no_branchAsync()
    {
        FakeGitReader git = new() { Branch = null };

        GitChangeLoad load = await GitChangeLoader.LoadAsync(Request(), git, GitHub(), Token);

        Assert.Null(load.Problem);
        Assert.Null(load.LoadedChange.Branch);
    }
}
