using Sy11a.Git.Inputs;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The read-only git of the gate (0010 R-005): the command list is closed, so is the option list of every command on it, and a
/// write command or a write option throws before git runs.
/// </summary>
public sealed class GitCliReaderAllowListTests
{
    [Fact]
    public void AllowedCommands_is_the_closed_read_only_list()
    {
        string[] expected =
        [
            "cat-file", "diff", "for-each-ref", "log", "ls-tree", "merge-base", "rev-parse", "symbolic-ref",
        ];

        Assert.Equal(expected, GitCliReader.AllowedCommands.Order(StringComparer.Ordinal).ToArray());
    }

    [Theory]
    [InlineData("commit")]
    [InlineData("push")]
    [InlineData("update-ref")]
    [InlineData("branch")]
    [InlineData("checkout")]
    [InlineData("reset")]
    [InlineData("config")]
    [InlineData("fetch")]
    [InlineData("tag")]
    [InlineData("show")]
    [InlineData("ls-files")]
    public void AllowedCommands_holds_no_write_command_and_no_unused_one(string command)
        => Assert.DoesNotContain(command, GitCliReader.AllowedCommands);

    [Theory]
    [InlineData("commit", "-m", "x")]
    [InlineData("push", "origin", "master")]
    [InlineData("update-ref", "refs/heads/x", "HEAD")]
    [InlineData("branch", "-m", "old", "new")]
    [InlineData("checkout", "-b", "x")]
    [InlineData("reset", "--hard")]
    [InlineData("show", "a:path")]
    [InlineData("show", "a:path", "--")]
    [InlineData("ls-files")]
    public void A_command_that_is_not_on_the_list_throws_before_git_runs(params string[] arguments)
    {
        GitCommandRefusedException ex = Assert.Throws<GitCommandRefusedException>(() => GitCliReader.EnsureAllowed(arguments));

        Assert.Contains(arguments[0], ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("diff", "--output=/x", "a", "b")]
    [InlineData("diff", "--name-status", "--output=/x", "a", "b")]
    [InlineData("log", "--output=f")]
    [InlineData("log", "--format=%H", "--output=f", "a..b")]
    [InlineData("cat-file", "--output=f", "blob", "x")]
    [InlineData("for-each-ref", "--output=f")]
    [InlineData("ls-tree", "--output=f", "a")]
    [InlineData("merge-base", "--output=f", "a", "b")]
    [InlineData("rev-parse", "--output=f", "a")]
    [InlineData("symbolic-ref", "--quiet", "--output=f", "HEAD")]
    public void A_write_option_throws_before_git_runs(params string[] arguments)
    {
        GitCommandRefusedException ex = Assert.Throws<GitCommandRefusedException>(() => GitCliReader.EnsureAllowed(arguments));

        Assert.Contains("--output=", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("diff", "--bogus", "a", "b")]
    [InlineData("diff", "-p", "a", "b")]
    [InlineData("diff", "--format=%H", "a", "b")]
    [InlineData("for-each-ref", "--bogus")]
    [InlineData("for-each-ref", "--sort=refname")]
    [InlineData("log", "--bogus")]
    [InlineData("log", "--stat", "a..b")]
    [InlineData("ls-tree", "--bogus", "a")]
    [InlineData("merge-base", "--bogus", "a", "b")]
    [InlineData("merge-base", "--all", "a", "b")]
    [InlineData("rev-parse", "--bogus", "a")]
    [InlineData("rev-parse", "--git-dir")]
    [InlineData("cat-file", "--bogus", "x")]
    [InlineData("cat-file", "-p", "a:path")]
    [InlineData("cat-file", "--batch")]
    [InlineData("cat-file", "--batch-check", "a:path")]
    [InlineData("cat-file", "-e", "a:path")]
    [InlineData("cat-file", "blob", "--textconv", "a:path")]
    [InlineData("cat-file", "--textconv", "a:path")]
    [InlineData("cat-file", "--filters", "a:path")]
    [InlineData("cat-file", "blob", "--filters", "a:path")]
    [InlineData("cat-file", "--batch-command")]
    [InlineData("cat-file", "--path=x", "--textconv", "a:path")]
    [InlineData("cat-file", "blob", "--path=x", "a:path")]
    [InlineData("cat-file", "-p", "blob", "a:path")]
    [InlineData("cat-file", "blob", "a:path", "--batch")]
    [InlineData("symbolic-ref", "--quiet", "--bogus", "HEAD")]
    public void An_unknown_option_of_an_allowed_command_throws(params string[] arguments)
    {
        GitCommandRefusedException ex = Assert.Throws<GitCommandRefusedException>(() => GitCliReader.EnsureAllowed(arguments));

        Assert.Contains("is not an allowed option", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rev-parse", "--verify", "--end-of-options", "--output=x")]
    [InlineData("cat-file", "blob", "-x:path")]
    [InlineData("ls-tree", "-r", "--name-only", "-z", "--foo")]
    public void A_positional_that_starts_with_a_dash_throws(params string[] arguments)
        => _ = Assert.Throws<GitCommandRefusedException>(() => GitCliReader.EnsureAllowed(arguments));

    [Fact]
    public void symbolic_ref_that_writes_HEAD_throws()
        => _ = Assert.Throws<GitCommandRefusedException>(() => GitCliReader.EnsureAllowed(["symbolic-ref", "HEAD", "refs/heads/x"]));

    [Fact]
    public void symbolic_ref_with_quiet_and_a_second_ref_throws()
        => _ = Assert.Throws<GitCommandRefusedException>(() => GitCliReader.EnsureAllowed(["symbolic-ref", "--quiet", "HEAD", "refs/heads/x"]));

    [Fact]
    public void symbolic_ref_with_a_second_ref_after_end_of_options_throws()
        => _ = Assert.Throws<GitCommandRefusedException>(() => GitCliReader.EnsureAllowed(["symbolic-ref", "--quiet", "--", "HEAD", "refs/heads/x"]));

    [Fact]
    public void A_write_option_before_end_of_options_throws()
    {
        GitCommandRefusedException ex = Assert.Throws<GitCommandRefusedException>(() => GitCliReader.EnsureAllowed(["log", "--output=x", "--", "p"]));

        Assert.Contains("--output=", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void symbolic_ref_delete_option_throws()
        => _ = Assert.Throws<GitCommandRefusedException>(() => GitCliReader.EnsureAllowed(["symbolic-ref", "--quiet", "-d", "HEAD"]));

    [Fact]
    public void symbolic_ref_without_quiet_throws()
        => _ = Assert.Throws<GitCommandRefusedException>(() => GitCliReader.EnsureAllowed(["symbolic-ref", "HEAD"]));

    [Fact]
    public void An_empty_argument_list_throws()
        => _ = Assert.Throws<GitCommandRefusedException>(() => GitCliReader.EnsureAllowed([]));

    [Fact]
    public void symbolic_ref_read_with_quiet_short_and_one_ref_passes()
        => GitCliReader.EnsureAllowed(["symbolic-ref", "--quiet", "--short", "HEAD"]);

    [Theory]
    [InlineData("rev-parse", "--verify", "HEAD")]
    [InlineData("rev-parse", "--verify", "--quiet", "a@{upstream}")]
    [InlineData("rev-parse", "--verify", "--end-of-options", "a^{commit}")]
    [InlineData("log", "--format=%H", "a..b")]
    [InlineData("log", "--format=%H%x00%P%x00%B%x1e", "--reverse", "a..b")]
    [InlineData("diff", "--name-status", "a", "b")]
    [InlineData("diff", "--name-status", "--no-renames", "-z", "a", "b")]
    [InlineData("merge-base", "a", "b")]
    [InlineData("for-each-ref", "refs/remotes")]
    [InlineData("for-each-ref", "--contains", "a", "--format=%(refname)", "refs/remotes")]
    [InlineData("cat-file", "blob", "a:path")]
    [InlineData("ls-tree", "-r", "a")]
    [InlineData("ls-tree", "-r", "--name-only", "-z", "a")]
    [InlineData("ls-tree", "--full-tree", "a")]
    [InlineData("ls-tree", "--full-tree", "-z", "sha", "--", "-notes.md")]
    [InlineData("log", "--", "--output=x")]
    public void A_read_command_passes(params string[] arguments)
        => GitCliReader.EnsureAllowed(arguments);
}
