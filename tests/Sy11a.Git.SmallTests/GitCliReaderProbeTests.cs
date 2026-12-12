using System.Globalization;
using Sy11a.Gate.Affected;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The probes of the git reader that answer "not there" (0010 R-001): a git that exits non-zero is the answer null or false, and a git
/// that cannot be started at all is still a <see cref="GitReadException"/>. A delegate takes the place of git, so none is started.
/// </summary>
public sealed class GitCliReaderProbeTests
{
    private const string Root = "/not-a-repository-git-is-never-started";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static GitCliReader Reader(Func<IReadOnlyList<string>, string> answer)
        => new(Root, (arguments, _) => Task.FromResult(answer(arguments)));

    private static AffectedException Exited(IReadOnlyList<string> arguments, int code = 1)
        => new("git " + string.Join(' ', arguments) + " failed (exit " + code.ToString(CultureInfo.InvariantCulture) + "): ");

    private static AffectedException NotStarted(IReadOnlyList<string> arguments)
        => new("git " + string.Join(' ', arguments) + " could not be started: No such file or directory");

    [Fact]
    public async Task Exit_1_is_no_branch_for_the_current_branchAsync()
    {
        GitCliReader reader = Reader(arguments => throw Exited(arguments, 1));

        Assert.Null(await reader.CurrentBranchAsync(Token));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(128)]
    [InlineData(129)]
    public async Task Any_other_exit_of_a_probe_is_a_failure_and_not_an_answerAsync(int code)
    {
        GitCliReader reader = Reader(arguments => throw Exited(arguments, code));

        _ = await Assert.ThrowsAsync<GitReadException>(async () => await reader.CurrentBranchAsync(Token));
        _ = await Assert.ThrowsAsync<GitReadException>(async () => await reader.DefaultBaseRefAsync(Token));
        _ = await Assert.ThrowsAsync<GitReadException>(async () => await reader.DefaultBaseIsDeclaredAsync(Token));
        _ = await Assert.ThrowsAsync<GitReadException>(async () => await reader.IsBranchPushedAsync("feature/x", Token));
    }

    [Fact]
    public async Task A_non_zero_exit_of_every_probe_is_no_default_baseAsync()
    {
        GitCliReader reader = Reader(arguments => throw Exited(arguments));

        Assert.Null(await reader.DefaultBaseRefAsync(Token));
    }

    [Fact]
    public async Task A_non_zero_exit_of_the_upstream_probe_is_a_branch_that_is_not_pushedAsync()
    {
        GitCliReader reader = Reader(arguments => arguments[0] is "for-each-ref" ? string.Empty : throw Exited(arguments));

        Assert.False(await reader.IsBranchPushedAsync("feature/x", Token));
    }

    [Fact]
    public async Task A_non_zero_exit_of_a_fallback_probe_moves_on_to_the_next_fallbackAsync()
    {
        GitCliReader reader = Reader(arguments => arguments switch
        {
            ["symbolic-ref", ..] => throw Exited(arguments),
            [.., "origin/master"] => throw Exited(arguments),
            _ => "abc123\n",
        });

        Assert.Equal("origin/main", await reader.DefaultBaseRefAsync(Token));
    }

    [Fact]
    public async Task A_git_that_cannot_start_is_a_GitReadException_for_every_probeAsync()
    {
        GitCliReader reader = Reader(arguments => throw NotStarted(arguments));

        _ = await Assert.ThrowsAsync<GitReadException>(async () => await reader.CurrentBranchAsync(Token));
        _ = await Assert.ThrowsAsync<GitReadException>(async () => await reader.DefaultBaseRefAsync(Token));
        _ = await Assert.ThrowsAsync<GitReadException>(async () => await reader.IsBranchPushedAsync("feature/x", Token));
    }

    [Fact]
    public async Task The_failure_of_a_git_that_cannot_start_keeps_its_message_and_its_causeAsync()
    {
        GitCliReader reader = Reader(arguments => throw NotStarted(arguments));

        GitReadException error = await Assert.ThrowsAsync<GitReadException>(async () => await reader.CurrentBranchAsync(Token));

        AffectedException inner = Assert.IsType<AffectedException>(error.InnerException);
        Assert.Equal(inner.Message, error.Message);
        Assert.Contains("could not be started", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_probe_that_throws_something_else_is_not_swallowedAsync()
    {
        GitCliReader reader = Reader(static _ => throw new InvalidOperationException("boom"));

        _ = await Assert.ThrowsAsync<InvalidOperationException>(async () => await reader.CurrentBranchAsync(Token));
    }
}
