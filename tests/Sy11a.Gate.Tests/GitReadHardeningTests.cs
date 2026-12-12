using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The pure parts of the bounded git read (case 0011 R-005): the one sanitiser that every untrusted text passes through on its way into a failure message, and the command text a
/// failure names. No process is started.
/// </summary>
public sealed class GitReadHardeningTests
{
    // ---- BoundedGit.Sanitized

    [Fact]
    public void Plain_text_and_non_ascii_letters_are_unchanged()
    {
        Assert.Equal("fatal: not a git repository üé 日本", BoundedGit.Sanitized("fatal: not a git repository üé 日本"));
        Assert.Equal(string.Empty, BoundedGit.Sanitized(string.Empty));
    }

    [Theory]
    [InlineData("a\nb", "a?b")]
    [InlineData("a\rb", "a?b")]
    [InlineData("a\tb", "a?b")]
    [InlineData("a\0b", "a?b")]
    [InlineData("a\u001bb", "a?b")]
    [InlineData("a\u007fb", "a?b")]
    [InlineData("a\u0085b", "a?b")]
    [InlineData("a\u009fb", "a?b")]
    [InlineData("a\u2028b", "a?b")]
    [InlineData("a\u2029b", "a?b")]
    [InlineData("a\u200eb", "a?b")]
    [InlineData("a\u200fb", "a?b")]
    [InlineData("a\u202ab", "a?b")]
    [InlineData("a\u202bb", "a?b")]
    [InlineData("a\u202cb", "a?b")]
    [InlineData("a\u202db", "a?b")]
    [InlineData("a\u202eb", "a?b")]
    [InlineData("a\u2066b", "a?b")]
    [InlineData("a\u2067b", "a?b")]
    [InlineData("a\u2068b", "a?b")]
    [InlineData("a\u2069b", "a?b")]
    public void A_control_a_line_separator_or_a_bidi_control_becomes_a_question_mark(string text, string expected)
        => Assert.Equal(expected, BoundedGit.Sanitized(text));

    [Theory]
    [InlineData("a‧b")]
    [InlineData("a\u202fb")]
    [InlineData("a⁥b")]
    [InlineData("a\u206ab")]
    [InlineData("a\u00a0b")]
    [InlineData("a b")]
    public void The_neighbours_of_the_refused_ranges_are_left_alone(string text)
        => Assert.Equal(text, BoundedGit.Sanitized(text));

    [Fact]
    public void No_message_carries_more_than_300_characters_of_untrusted_text()
    {
        Assert.Equal(new string('a', 300), BoundedGit.Sanitized(new string('a', 300)));
        Assert.Equal(new string('a', 300), BoundedGit.Sanitized(new string('a', 301)));
        Assert.Equal(new string('a', 300), BoundedGit.Sanitized(new string('a', 5000)));
    }

    [Fact]
    public void The_cap_comes_first_so_a_refused_character_past_it_is_not_even_looked_at()
    {
        string text = new string('a', 299) + "\ntail";

        Assert.Equal(new string('a', 299) + "?", BoundedGit.Sanitized(text));
        Assert.Equal(new string('a', 300), BoundedGit.Sanitized(new string('a', 300) + "\n"));
    }

    // ---- BoundedGit.CommandText

    [Fact]
    public void The_command_text_is_git_and_the_arguments_joined_by_spaces()
    {
        Assert.Equal("git rev-parse --verify --end-of-options HEAD^{commit}", BoundedGit.CommandText(["rev-parse", "--verify", "--end-of-options", "HEAD^{commit}"]));
        Assert.Equal("git ", BoundedGit.CommandText([]));
    }
}
