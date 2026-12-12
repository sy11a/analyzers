using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// One <c>.gitignore</c> text read into patterns as <c>gitignore(5)</c> writes it (0010 R-068): comments, blank lines,
/// trailing spaces, line ends, a byte order mark, negation, directory-only and anchored lines, and their escapes.
/// </summary>
public sealed class GitIgnorePatternTests
{
    [Theory]
    [InlineData("", "bin\n", "bin", false, false, false)]
    [InlineData("", "bin/\n", "bin", false, true, false)]
    [InlineData("", "/bin/\n", "bin", false, true, true)]
    [InlineData("", "src/bin\n", "src/bin", false, false, true)]
    [InlineData("", "!bin/\n", "bin", true, true, false)]
    [InlineData("src/App", "!bin/\n", "bin", true, true, false)]
    [InlineData("", "bin/   \n", "bin", false, true, false)]
    [InlineData("", "\uFEFFbin/\n", "bin", false, true, false)]
    public void One_line_is_one_pattern_with_its_base_glob_and_flags(string baseDirectory, string text, string glob, bool negated, bool directoryOnly, bool anchored)
        => Assert.Equal(new GitIgnorePattern(baseDirectory, glob, negated, directoryOnly, anchored), Assert.Single(GitIgnorePattern.Parse(baseDirectory, text)));

    [Theory]
    [InlineData("\\#bin\n", "#bin", "bin")]
    [InlineData("\\!bin\n", "!bin", "bin")]
    [InlineData("bin\\ \n", "bin ", "bin")]
    public void An_escaped_character_is_literal_and_does_not_comment_negate_or_trim(string text, string matched, string unmatched)
    {
        GitIgnorePattern pattern = Assert.Single(GitIgnorePattern.Parse(string.Empty, text));

        Assert.False(pattern.Negated);
        Assert.Equal((true, false), (Wildmatch.IsMatch(pattern.Glob, matched), Wildmatch.IsMatch(pattern.Glob, unmatched)));
    }

    [Theory]
    [InlineData("# build output\n\n   \n#bin/\n", "", "")]
    [InlineData("bin/\r\nobj/\r\n", "bin,obj", "False,False")]
    [InlineData("*.log\nbin/", "*.log,bin", "False,False")]
    [InlineData("bin/\n!bin/\nobj/\n", "bin,bin,obj", "False,True,False")]
    public void The_lines_of_a_file_give_their_patterns_in_file_order(string text, string globs, string negations)
    {
        IReadOnlyList<GitIgnorePattern> patterns = GitIgnorePattern.Parse(string.Empty, text);

        Assert.Equal(globs, string.Join(',', patterns.Select(static pattern => pattern.Glob)));
        Assert.Equal(negations, string.Join(',', patterns.Select(static pattern => pattern.Negated)));
    }
}
