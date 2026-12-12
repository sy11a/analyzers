using Sy11a.Gate.Affected;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.Tests;

/// <summary>
/// The git reader on real fixture repositories (0010 R-001, R-005): commits, paths, pushed state, the branch and the default base.
/// </summary>
public sealed class GitCliReaderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Commits_come_oldest_first_with_their_parents_and_full_messagesAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: true, Token);
        GitCliReader reader = new(fixture.WorkDirectory);
        string baseSha = (await fixture.GitAsync(Token, "rev-parse", "HEAD")).Trim();
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "feature/x");
        const string FirstMessage = "feat: first\n\nA body paragraph\nover two lines.\n\nCloses #12";
        const string SecondMessage = "fix: second";
        string first = await fixture.CommitFileAsync("a.txt", "a\n", FirstMessage, Token);
        string second = await fixture.CommitFileAsync("b.txt", "b\n", SecondMessage, Token);

        IReadOnlyList<GitCommit> commits = await reader.CommitsAsync(baseSha, second, Token);

        Assert.Equal(2, commits.Count);
        Assert.Equal(first, commits[0].Sha);
        Assert.Equal([baseSha], commits[0].Parents);
        Assert.Equal(FirstMessage, commits[0].Message);
        Assert.Equal(second, commits[1].Sha);
        Assert.Equal([first], commits[1].Parents);
        Assert.Equal(SecondMessage, commits[1].Message);
    }

    [Fact]
    public async Task Commits_of_an_empty_range_are_emptyAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: false, Token);
        GitCliReader reader = new(fixture.WorkDirectory);
        string head = await reader.ResolveShaAsync("HEAD", Token);

        Assert.Empty(await reader.CommitsAsync(head, head, Token));
    }

    [Fact]
    public async Task A_merge_commit_has_two_parentsAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: false, Token);
        GitCliReader reader = new(fixture.WorkDirectory);
        string baseSha = await reader.ResolveShaAsync("HEAD", Token);
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "side");
        string side = await fixture.CommitFileAsync("side.txt", "s\n", "feat: side", Token);
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "master");
        string main = await fixture.CommitFileAsync("main.txt", "m\n", "feat: main", Token);
        _ = await fixture.GitAsync(Token, "merge", "--quiet", "--no-ff", "-m", "Merge side", "side");
        string merge = await reader.ResolveShaAsync("HEAD", Token);

        IReadOnlyList<GitCommit> commits = await reader.CommitsAsync(baseSha, merge, Token);

        GitCommit mergeCommit = Assert.Single(commits, c => c.Sha == merge);
        Assert.Equal([main, side], mergeCommit.Parents);
        Assert.Equal("Merge side", mergeCommit.Message);
    }

    [Fact]
    public async Task Changed_paths_carry_their_status_and_a_rename_is_a_deletion_and_an_additionAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: false, Token);
        GitCliReader reader = new(fixture.WorkDirectory);
        _ = await fixture.CommitFileAsync("keep.txt", "one\n", "chore: keep", Token);
        _ = await fixture.CommitFileAsync("gone.txt", "two\n", "chore: gone", Token);
        _ = await fixture.CommitFileAsync("old-name.txt", "a file with enough lines\nto be seen as the same file\nafter a rename\n", "chore: old", Token);
        string baseSha = await reader.ResolveShaAsync("HEAD", Token);
        await File.WriteAllTextAsync(Path.Combine(fixture.WorkDirectory, "keep.txt"), "one\nchanged\n", Token);
        _ = await fixture.GitAsync(Token, "rm", "--quiet", "gone.txt");
        _ = await fixture.GitAsync(Token, "mv", "old-name.txt", "new-name.txt");
        _ = await fixture.GitAsync(Token, "add", "keep.txt");
        _ = await fixture.CommitAsync("feat: change", Token);
        _ = await fixture.CommitFileAsync("docs/sub/added.md", "new\n", "docs: add", Token);
        string head = await reader.ResolveShaAsync("HEAD", Token);

        IReadOnlyList<ChangedPath> paths = await reader.ChangedPathsAsync(baseSha, head, Token);

        ChangedPath[] expected =
        [
            new("docs/sub/added.md", 'A'),
            new("gone.txt", 'D'),
            new("keep.txt", 'M'),
            new("new-name.txt", 'A'),
            new("old-name.txt", 'D'),
        ];
        ChangedPath[] actual = [.. paths.OrderBy(p => p.Path, StringComparer.Ordinal)];
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task A_commit_on_origin_is_pushed_and_a_new_one_is_notAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: true, Token);
        GitCliReader reader = new(fixture.WorkDirectory);
        string pushed = await reader.ResolveShaAsync("HEAD", Token);
        string local = await fixture.CommitFileAsync("local.txt", "x\n", "feat: local", Token);

        Assert.True(await reader.IsCommitPushedAsync(pushed, Token));
        Assert.False(await reader.IsCommitPushedAsync(local, Token));
    }

    [Fact]
    public async Task A_commit_becomes_pushed_once_its_branch_is_pushedAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: true, Token);
        GitCliReader reader = new(fixture.WorkDirectory);
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "feature/x");
        string commit = await fixture.CommitFileAsync("f.txt", "f\n", "feat: f", Token);
        Assert.False(await reader.IsCommitPushedAsync(commit, Token));

        _ = await fixture.GitAsync(Token, "push", "--quiet", "origin", "feature/x");

        Assert.True(await reader.IsCommitPushedAsync(commit, Token));
    }

    [Fact]
    public async Task A_branch_on_origin_is_pushed_and_a_new_one_is_notAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: true, Token);
        GitCliReader reader = new(fixture.WorkDirectory);
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "feature/new");

        Assert.True(await reader.IsBranchPushedAsync("master", Token));
        Assert.False(await reader.IsBranchPushedAsync("feature/new", Token));

        _ = await fixture.GitAsync(Token, "push", "--quiet", "origin", "feature/new");

        Assert.True(await reader.IsBranchPushedAsync("feature/new", Token));
    }

    [Fact]
    public async Task Nothing_is_pushed_in_a_repository_without_a_remoteAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: false, Token);
        GitCliReader reader = new(fixture.WorkDirectory);
        string head = await reader.ResolveShaAsync("HEAD", Token);

        Assert.False(await reader.IsCommitPushedAsync(head, Token));
        Assert.False(await reader.IsBranchPushedAsync("master", Token));
    }

    [Fact]
    public async Task The_current_branch_is_its_name_and_a_detached_head_has_noneAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: false, Token);
        GitCliReader reader = new(fixture.WorkDirectory);
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "feature/x");
        Assert.Equal("feature/x", await reader.CurrentBranchAsync(Token));

        _ = await fixture.GitAsync(Token, "checkout", "--quiet", "--detach");

        Assert.Null(await reader.CurrentBranchAsync(Token));
    }

    [Fact]
    public async Task The_default_base_is_origin_head_when_the_repository_has_itAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("trunk", withOrigin: true, Token);
        _ = await fixture.GitAsync(Token, "remote", "set-head", "origin", "trunk");
        GitCliReader reader = new(fixture.WorkDirectory);

        Assert.Equal("origin/trunk", await reader.DefaultBaseRefAsync(Token));
    }

    [Theory]
    [InlineData("master")]
    [InlineData("main")]
    public async Task The_default_base_falls_back_to_the_remote_master_or_main_without_origin_headAsync(string branch)
    {
        using GitFixture fixture = await GitFixture.CreateAsync(branch, withOrigin: true, Token);
        GitCliReader reader = new(fixture.WorkDirectory);

        Assert.Equal("origin/" + branch, await reader.DefaultBaseRefAsync(Token));
    }

    [Fact]
    public async Task The_default_base_is_declared_only_when_origin_head_is_setAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("trunk", withOrigin: true, Token);
        GitCliReader reader = new(fixture.WorkDirectory);

        Assert.False(await reader.DefaultBaseIsDeclaredAsync(Token));

        _ = await fixture.GitAsync(Token, "remote", "set-head", "origin", "trunk");

        Assert.True(await reader.DefaultBaseIsDeclaredAsync(Token));
    }

    [Fact]
    public async Task There_is_no_default_base_without_a_remoteAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: false, Token);
        GitCliReader reader = new(fixture.WorkDirectory);

        Assert.Null(await reader.DefaultBaseRefAsync(Token));
    }

    [Fact]
    public async Task A_rev_that_names_nothing_failsAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: false, Token);
        GitCliReader reader = new(fixture.WorkDirectory);

        GitReadException error = await Assert.ThrowsAsync<GitReadException>(async () => await reader.ResolveShaAsync("no-such-ref", Token));

        _ = Assert.IsType<AffectedException>(error.InnerException);
    }

    [Fact]
    public async Task The_merge_base_is_where_the_branch_leftAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: false, Token);
        GitCliReader reader = new(fixture.WorkDirectory);
        string fork = await reader.ResolveShaAsync("HEAD", Token);
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "feature/x");
        _ = await fixture.CommitFileAsync("f.txt", "f\n", "feat: f", Token);
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "master");
        _ = await fixture.CommitFileAsync("m.txt", "m\n", "feat: m", Token);

        Assert.Equal(fork, await reader.MergeBaseAsync("master", "feature/x", Token));
    }

    [Fact]
    public async Task Files_are_read_and_listed_at_a_shaAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: false, Token);
        GitCliReader reader = new(fixture.WorkDirectory);
        string sha = await fixture.CommitFileAsync("dir/file.txt", "content\n", "chore: file", Token);

        Assert.Equal("content\n", await reader.ReadFileAtAsync(sha, "dir/file.txt", Token));
        Assert.Null(await reader.ReadFileAtAsync(sha, "missing.txt", Token));
        string[] files = [.. (await reader.ListFilesAtAsync(sha, Token)).Order(StringComparer.Ordinal)];
        Assert.Equal(["README.md", "dir/file.txt"], files);
    }

    [Fact]
    public async Task A_file_whose_name_starts_with_a_dash_is_read_and_a_missing_one_is_nullAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: false, Token);
        GitCliReader reader = new(fixture.WorkDirectory);
        string sha = await fixture.CommitFileAsync("-notes.md", "dash\n", "chore: dash", Token);

        Assert.Equal("dash\n", await reader.ReadFileAtAsync(sha, "-notes.md", Token));
        Assert.Null(await reader.ReadFileAtAsync(sha, "-absent.md", Token));
    }

    [Fact]
    public async Task The_reader_leaves_the_repository_as_it_found_itAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: true, Token);
        GitCliReader reader = new(fixture.WorkDirectory);
        string head = await reader.ResolveShaAsync("HEAD", Token);
        string before = await fixture.GitAsync(Token, "for-each-ref", "--format=%(refname) %(objectname)");
        string headBefore = await fixture.GitAsync(Token, "symbolic-ref", "HEAD");

        _ = await reader.CurrentBranchAsync(Token);
        _ = await reader.DefaultBaseRefAsync(Token);
        _ = await reader.IsBranchPushedAsync("master", Token);
        _ = await reader.IsCommitPushedAsync(head, Token);
        _ = await reader.CommitsAsync(head, head, Token);

        Assert.Equal(before, await fixture.GitAsync(Token, "for-each-ref", "--format=%(refname) %(objectname)"));
        Assert.Equal(headBefore, await fixture.GitAsync(Token, "symbolic-ref", "HEAD"));
    }

    [Fact]
    public async Task A_head_file_that_replaces_a_base_directory_of_the_same_name_has_no_base_fileAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: false, Token);
        (string baseSha, string headSha) = await ReplaceADirectoryWithAFileAsync(fixture, "settings", "now a file\n");
        GitCliReader reader = new(fixture.WorkDirectory);

        Assert.Null(await reader.ReadFileAtAsync(baseSha, "settings", Token));
        Assert.Equal("now a file\n", await reader.ReadFileAtAsync(headSha, "settings", Token));
        Assert.Null(await reader.ReadFileAtAsync(headSha, "settings/a.txt", Token));
    }

    // Commits `<path>/a.txt` (the base), then replaces the directory `path` by a file of the same name (the head).
    private static async Task<(string BaseSha, string HeadSha)> ReplaceADirectoryWithAFileAsync(GitFixture fixture, string path, string content)
    {
        string baseSha = await fixture.CommitFileAsync(path + "/a.txt", "a\n", "chore: dir", Token);
        _ = await fixture.GitAsync(Token, "rm", "--quiet", "-r", path);
        string headSha = await fixture.CommitFileAsync(path, content, "chore: file", Token);
        return (baseSha, headSha);
    }
}
