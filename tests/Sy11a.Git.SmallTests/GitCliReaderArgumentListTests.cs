using Sy11a.Gate.Affected;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The argument lists the git reader builds (0010 R-005): a recording delegate takes the place of git, every <c>IGitReader</c>
/// method is called, and every list it recorded is the expected one and passes the allow-list.
/// </summary>
public sealed class GitCliReaderArgumentListTests
{
    private const string Root = "/not-a-repository-git-is-never-started";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static void AssertRecorded(Recorder recorder, params string[][] expected)
    {
        Assert.NotEmpty(recorder.Calls);
        Assert.All(recorder.Calls, arguments => GitCliReader.EnsureAllowed(arguments));
        Assert.Equal(expected.Length, recorder.Calls.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], recorder.Calls[i]);
        }
    }

    [Fact]
    public async Task ResolveShaAsync_builds_the_peeling_rev_parse_after_end_of_optionsAsync()
    {
        Recorder recorder = new(_ => "abc123\n");
        GitCliReader reader = Reader(recorder);

        string sha = await reader.ResolveShaAsync("origin/master", Token);

        Assert.Equal("abc123", sha);
        AssertRecorded(recorder, ["rev-parse", "--verify", "--end-of-options", "origin/master^{commit}"]);
    }

    [Fact]
    public async Task CurrentBranchAsync_builds_the_quiet_short_symbolic_ref_of_HEADAsync()
    {
        Recorder recorder = new(_ => "feature/x\n");
        GitCliReader reader = Reader(recorder);

        string? branch = await reader.CurrentBranchAsync(Token);

        Assert.Equal("feature/x", branch);
        AssertRecorded(recorder, ["symbolic-ref", "--quiet", "--short", "HEAD"]);
    }

    [Fact]
    public async Task DefaultBaseRefAsync_asks_origin_HEAD_firstAsync()
    {
        Recorder recorder = new(_ => "origin/master\n");
        GitCliReader reader = Reader(recorder);

        string? baseRef = await reader.DefaultBaseRefAsync(Token);

        Assert.Equal("origin/master", baseRef);
        AssertRecorded(recorder, ["symbolic-ref", "--quiet", "--short", "refs/remotes/origin/HEAD"]);
    }

    [Fact]
    public async Task DefaultBaseRefAsync_falls_back_to_origin_main_after_origin_masterAsync()
    {
        Recorder recorder = new(arguments => arguments[^1] is "origin/main" ? "abc123\n" : throw Failed(arguments));
        GitCliReader reader = Reader(recorder);

        string? baseRef = await reader.DefaultBaseRefAsync(Token);

        Assert.Equal("origin/main", baseRef);
        AssertRecorded(
            recorder,
            ["symbolic-ref", "--quiet", "--short", "refs/remotes/origin/HEAD"],
            ["rev-parse", "--verify", "--quiet", "origin/master"],
            ["rev-parse", "--verify", "--quiet", "origin/main"]);
    }

    [Fact]
    public async Task MergeBaseAsync_builds_merge_base_with_the_two_revsAsync()
    {
        Recorder recorder = new(_ => "abc123\n");
        GitCliReader reader = Reader(recorder);

        string sha = await reader.MergeBaseAsync("origin/release", "HEAD", Token);

        Assert.Equal("abc123", sha);
        AssertRecorded(recorder, ["merge-base", "origin/release", "HEAD"]);
    }

    [Fact]
    public async Task CommitsAsync_builds_the_reverse_log_of_the_rangeAsync()
    {
        Recorder recorder = new(_ => "s1\0\0feat: one\n\u001e\ns2\0s1\0fix: two\n\u001e");
        GitCliReader reader = Reader(recorder);

        IReadOnlyList<GitCommit> commits = await reader.CommitsAsync("base1", "head1", Token);

        Assert.Equal(["s1", "s2"], commits.Select(c => c.Sha), StringComparer.Ordinal);
        AssertRecorded(recorder, ["log", "--format=%H%x00%P%x00%B%x1e", "--reverse", "base1..head1"]);
    }

    [Fact]
    public async Task ChangedPathsAsync_builds_the_name_status_diff_without_renamesAsync()
    {
        Recorder recorder = new(_ => "M\0src/a.txt\0A\0b.txt\0");
        GitCliReader reader = Reader(recorder);

        IReadOnlyList<ChangedPath> paths = await reader.ChangedPathsAsync("base1", "head1", Token);

        Assert.Equal([new ChangedPath("src/a.txt", 'M'), new ChangedPath("b.txt", 'A')], paths);
        AssertRecorded(recorder, ["diff", "--name-status", "--no-renames", "-z", "base1", "head1"]);
    }

    [Fact]
    public async Task IsCommitPushedAsync_builds_for_each_ref_contains_over_the_remote_refsAsync()
    {
        Recorder recorder = new(_ => "refs/remotes/origin/feature/x\n");
        GitCliReader reader = Reader(recorder);

        bool pushed = await reader.IsCommitPushedAsync("abc123", Token);

        Assert.True(pushed);
        AssertRecorded(recorder, ["for-each-ref", "--contains", "abc123", "--format=%(refname)", "refs/remotes"]);
    }

    [Fact]
    public async Task IsBranchPushedAsync_stops_at_the_remote_ref_when_there_is_oneAsync()
    {
        Recorder recorder = new(_ => "refs/remotes/origin/feature/x\n");
        GitCliReader reader = Reader(recorder);

        bool pushed = await reader.IsBranchPushedAsync("feature/x", Token);

        Assert.True(pushed);
        AssertRecorded(recorder, ["for-each-ref", "--format=%(refname)", "refs/remotes/*/feature/x"]);
    }

    [Fact]
    public async Task IsBranchPushedAsync_asks_for_the_upstream_when_no_remote_ref_holds_the_branchAsync()
    {
        Recorder recorder = new(arguments => arguments[0] is "for-each-ref" ? string.Empty : "origin/feature/x\n");
        GitCliReader reader = Reader(recorder);

        bool pushed = await reader.IsBranchPushedAsync("feature/x", Token);

        Assert.True(pushed);
        AssertRecorded(
            recorder,
            ["for-each-ref", "--format=%(refname)", "refs/remotes/*/feature/x"],
            ["rev-parse", "--verify", "--quiet", "feature/x@{upstream}"]);
    }

    // ReadFileAtAsync and ListFilesAtAsync run their git through the shared library, not through the delegate, so the
    // recorder cannot see them: the lists they check are the ones the library runs, and a rev that starts with a dash
    // is refused before the library starts git (the root is no repository, so a call that got past the check would fail
    // with another exception).
    [Theory]
    [InlineData("--output=f")]
    [InlineData("-x")]
    public async Task ReadFileAtAsync_refuses_a_sha_that_looks_like_an_option_before_git_runsAsync(string sha)
    {
        GitCliReader reader = Reader(new Recorder(_ => string.Empty));

        _ = Assert.IsType<GitCommandRefusedException>(await FailureInsideAsync(async () => await reader.ReadFileAtAsync(sha, "a.txt", Token)));
    }

    [Theory]
    [InlineData("--output=f")]
    [InlineData("-x")]
    public async Task ListFilesAtAsync_refuses_a_sha_that_looks_like_an_option_before_git_runsAsync(string sha)
    {
        GitCliReader reader = Reader(new Recorder(_ => string.Empty));

        _ = Assert.IsType<GitCommandRefusedException>(await FailureInsideAsync(async () => await reader.ListFilesAtAsync(sha, Token)));
    }

    [Fact]
    public void The_lists_the_shared_library_runs_for_file_reads_pass_the_allow_list()
    {
        GitCliReader.EnsureAllowed(["cat-file", "blob", "abc123:src/a.txt"]);
        GitCliReader.EnsureAllowed(["ls-tree", "--full-tree", "-z", "abc123", "--", "src/a.txt"]);
        GitCliReader.EnsureAllowed(["ls-tree", "-r", "--name-only", "-z", "abc123"]);
    }

    [Fact]
    public async Task A_list_the_allow_list_refuses_never_reaches_the_delegateAsync()
    {
        Recorder recorder = new(_ => string.Empty);
        GitCliReader reader = Reader(recorder);

        _ = Assert.IsType<GitCommandRefusedException>(await FailureInsideAsync(async () => await reader.ResolveShaAsync("--output=f", Token)));
        _ = Assert.IsType<GitCommandRefusedException>(await FailureInsideAsync(async () => await reader.MergeBaseAsync("--output=f", "HEAD", Token)));
        _ = Assert.IsType<GitCommandRefusedException>(await FailureInsideAsync(async () => await reader.IsCommitPushedAsync("--output=f", Token)));
        _ = Assert.IsType<GitCommandRefusedException>(await FailureInsideAsync(async () => await reader.CommitsAsync("-p", "HEAD", Token)));

        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task A_git_that_fails_reaches_the_caller_as_a_GitReadException_that_keeps_the_failureAsync()
    {
        GitCliReader reader = Reader(new Recorder(static arguments => throw Failed(arguments)));

        GitReadException error = await Assert.ThrowsAsync<GitReadException>(async () => await reader.ResolveShaAsync("main", Token));

        _ = Assert.IsType<AffectedException>(error.InnerException);
        Assert.Equal(error.InnerException.Message, error.Message);
        Assert.Contains("failed (exit 1)", error.Message, StringComparison.Ordinal);
    }

    // The reader wraps the guard's refusal in the one failure type of the reader, and keeps the refusal as the inner exception.
    // The call fails as a GitReadException; the failure inside it, which a refusal before git runs makes a GitCommandRefusedException.
    private static async Task<Exception?> FailureInsideAsync(Func<Task> call)
    {
        GitReadException error = await Assert.ThrowsAsync<GitReadException>(call);
        return error.InnerException;
    }

    private static GitCliReader Reader(Recorder recorder)
        => new(Root, async (arguments, ct) => await recorder.RunAsync(arguments, ct));

    private static AffectedException Failed(IReadOnlyList<string> arguments)
        => new("git " + string.Join(' ', arguments) + " failed (exit 1): ");

    // Stands in for git: records the argument list and answers with the canned output (or throws, as the shared library
    // does for a git that exits non-zero).
    private sealed class Recorder(Func<IReadOnlyList<string>, string> answer)
    {
        public List<IReadOnlyList<string>> Calls { get; } = [];

        public Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls.Add([.. arguments]);
            return Task.FromResult(answer(arguments));
        }
    }
}
