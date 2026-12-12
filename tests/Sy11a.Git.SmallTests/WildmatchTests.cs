using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The git pathname glob of the generated-output rules (0010 R-068, R-070): <c>*</c> and <c>?</c> stop at a slash, bracket
/// classes, escapes and the three <c>**</c> forms, matched ordinally with no regex.
/// </summary>
public sealed class WildmatchTests
{
    [Theory]
    [InlineData("bin", "bin", true)]
    [InlineData("bin", "Bin", false)]
    [InlineData("bin", "bin2", false)]
    [InlineData("*", "bin", true)]
    [InlineData("*", "src/bin", false)]
    [InlineData("src/*", "src/bin", true)]
    [InlineData("src/*", "src/App/bin", false)]
    [InlineData("*.log", "a.log", true)]
    [InlineData("*.log", "dir/a.log", false)]
    [InlineData("b?n", "bin", true)]
    [InlineData("b?n", "bn", false)]
    [InlineData("a?b", "a/b", false)]
    public void Star_and_question_mark_never_cross_a_slash(string glob, string path, bool expected)
        => Assert.Equal(expected, Wildmatch.IsMatch(glob, path));

    [Theory]
    [InlineData("[a-c]in", "bin", true)]
    [InlineData("[a-c]in", "din", false)]
    [InlineData("[!a]in", "bin", true)]
    [InlineData("[!a]in", "ain", false)]
    [InlineData("[^a]in", "ain", false)]
    [InlineData("[]x]in", "]in", true)]
    [InlineData("[]x]in", "xin", true)]
    [InlineData("v[[:digit:]]", "v1", true)]
    [InlineData("v[[:digit:]]", "vx", false)]
    [InlineData("[[:alpha:]]bj", "obj", true)]
    [InlineData("[[:alpha:]]bj", "1bj", false)]
    [InlineData("a[/]b", "a/b", false)]
    public void A_bracket_class_matches_one_character_of_its_set(string glob, string path, bool expected)
        => Assert.Equal(expected, Wildmatch.IsMatch(glob, path));

    [Theory]
    [InlineData("\\*", "*", true)]
    [InlineData("\\*", "a", false)]
    [InlineData("\\?", "?", true)]
    [InlineData("\\?", "a", false)]
    [InlineData("\\[a]", "[a]", true)]
    [InlineData("\\#bin", "#bin", true)]
    public void A_backslash_makes_the_next_character_literal(string glob, string path, bool expected)
        => Assert.Equal(expected, Wildmatch.IsMatch(glob, path));

    [Theory]
    [InlineData("**/bin", "bin", true)]
    [InlineData("**/bin", "src/App/bin", true)]
    [InlineData("**/bin", "src/App/bin2", false)]
    [InlineData("bin/**", "bin/a", true)]
    [InlineData("bin/**", "bin/a/b/c.dll", true)]
    [InlineData("bin/**", "bin", false)]
    [InlineData("a/**/b", "a/b", true)]
    [InlineData("a/**/b", "a/x/b", true)]
    [InlineData("a/**/b", "a/x/y/b", true)]
    [InlineData("a/**/b", "a/xb", false)]
    [InlineData("a**b", "axyb", true)]
    [InlineData("a**b", "a/b", false)]
    public void The_double_star_forms_span_directories_and_any_other_double_star_is_a_star(string glob, string path, bool expected)
        => Assert.Equal(expected, Wildmatch.IsMatch(glob, path));

    [Fact]
    public void A_long_glob_of_stars_against_a_path_that_does_not_match_ends()
    {
        string glob = string.Concat(Enumerable.Repeat("*a", 30)) + "b";
        string path = new('a', 200);

        Assert.False(Wildmatch.IsMatch(glob, path));
    }
}
