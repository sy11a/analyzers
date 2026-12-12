using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The read-only git runner of the gate (0011 R-005): the argument list is exact, and anything off it throws before git starts.
/// </summary>
public sealed class GitRunnerAllowListTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Rev_parse_show_toplevel_is_allowed()
        => GitRunner.EnsureAllowed(["rev-parse", "--show-toplevel"]);

    [Theory]
    [InlineData("rev-parse", "--show-toplevel", "--git-dir")]
    [InlineData("rev-parse", "--git-dir")]
    [InlineData("rev-parse")]
    [InlineData("--show-toplevel", "rev-parse")]
    [InlineData("REV-PARSE", "--show-toplevel")]
    [InlineData("commit", "-m", "x")]
    [InlineData("push", "origin", "master")]
    [InlineData("-c", "core.hooksPath=/x", "rev-parse", "--show-toplevel")]
    [InlineData("config", "user.name", "x")]
    [InlineData("fetch")]
    [InlineData("update-ref", "refs/heads/x", "HEAD")]
    public void A_list_that_is_not_exactly_allowed_is_refused(params string[] arguments)
    {
        GitCommandRefusedException ex = Assert.Throws<GitCommandRefusedException>(() => GitRunner.EnsureAllowed(arguments));

        Assert.Contains(arguments[^1], ex.Message, StringComparison.Ordinal);
        Assert.Contains("not an allowed command", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_list_is_refused()
        => _ = Assert.Throws<GitCommandRefusedException>(() => GitRunner.EnsureAllowed([]));

    [Fact]
    public void The_refusal_is_an_invalid_operation()
        => Assert.IsType<InvalidOperationException>(new GitCommandRefusedException("x"), exactMatch: false);

    [Theory]
    [InlineData("commit", "-m", "x")]
    [InlineData("rev-parse", "--show-toplevel", "--git-dir")]
    public async Task RunAsync_refuses_before_git_starts_even_in_a_directory_that_does_not_existAsync(params string[] arguments)
    {
        // A started git would fail on the missing working directory with another exception; the refusal comes first.
        _ = await Assert.ThrowsAsync<GitCommandRefusedException>(
            async () => await GitRunner.RunAsync("/this/directory/does/not/exist", arguments, allowFetch: false, deadline: null, Token));
    }

    [Theory]
    [InlineData("ls-remote", "--symref", "origin", "HEAD")]
    [InlineData("push")]
    public async Task RunAsync_refuses_a_network_run_without_a_deadline_before_the_allow_list_and_before_git_startsAsync(params string[] arguments)
    {
        // The deadline check comes first: not-allowed arguments give the ArgumentException, not the allow-list's refusal.
        ArgumentException ex = await Assert.ThrowsAsync<ArgumentException>(
            async () => await GitRunner.RunAsync(Path.GetTempPath(), arguments, allowFetch: true, deadline: null, Token));

        Assert.Equal("deadline", ex.ParamName);
    }

    /// <summary>
    /// The deadlines a network run must not take: zero, a negative one and the infinite timeout (minus one millisecond).
    /// </summary>
    public static TheoryData<TimeSpan> NotPositiveDeadlines { get; } =
    [
        TimeSpan.Zero,
        TimeSpan.FromSeconds(-1),
        Timeout.InfiniteTimeSpan,
    ];

    [Theory]
    [MemberData(nameof(NotPositiveDeadlines))]
    public async Task RunAsync_refuses_a_network_run_with_a_deadline_that_is_not_positive_before_the_allow_list_and_before_git_startsAsync(
        TimeSpan deadline)
    {
        // `push` is off the allow list: a deadline check that let the value through would answer with the allow-list's
        // refusal instead, and the bounded runner's own check (an ArgumentOutOfRangeException) is never reached either.
        ArgumentException ex = await Assert.ThrowsAsync<ArgumentException>(
            async () => await GitRunner.RunAsync("/this/directory/does/not/exist", ["push"], allowFetch: true, deadline, Token));

        Assert.Equal("deadline", ex.ParamName);
        Assert.Contains("needs a positive deadline", ex.Message, StringComparison.Ordinal);
    }
    /// <summary>
    /// The deadlines no run may take, for a local read and a network run alike: past the longest one (10 minutes), the
    /// bound is in effect none (#1229).
    /// </summary>
    public static TheoryData<TimeSpan, bool> DeadlinesPastTheLongest { get; } = new()
    {
        { TimeSpan.MaxValue, true },
        { TimeSpan.MaxValue, false },
        { TimeSpan.FromMinutes(11), true },
        { TimeSpan.FromMinutes(11), false },
    };

    // Fails on 52bed11c (#1229): a deadline far above any real one passed the check, and `push` met the allow list's
    // refusal instead of the deadline's ArgumentException.
    [Theory]
    [MemberData(nameof(DeadlinesPastTheLongest))]
    public async Task RunAsync_refuses_a_deadline_past_the_longest_before_the_allow_list_and_before_git_startsAsync(
        TimeSpan deadline, bool allowFetch)
    {
        ArgumentException ex = await Assert.ThrowsAsync<ArgumentException>(
            async () => await GitRunner.RunAsync("/this/directory/does/not/exist", ["push"], allowFetch, deadline, Token));

        Assert.Equal("deadline", ex.ParamName);
    }

    // The longest deadline itself is a bound: the run goes on to the allow list, which refuses `push`.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_takes_the_longest_deadline_and_goes_on_to_the_allow_listAsync(bool allowFetch)
    {
        _ = await Assert.ThrowsAsync<GitCommandRefusedException>(
            async () => await GitRunner.RunAsync("/this/directory/does/not/exist", ["push"], allowFetch, TimeSpan.FromMinutes(10), Token));
    }
}
