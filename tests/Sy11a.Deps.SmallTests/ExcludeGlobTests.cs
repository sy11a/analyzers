using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The exclude glob of <c>deps.tfm.excludeProjects</c> (case 0011, plan ruling "Excluded projects"): the <c>/</c>-separated
/// path globs that keep a tracked project out of SYV0022. <c>**</c> stands for any number of whole segments, <c>*</c> for a
/// run inside one segment, <c>?</c> for one character, and every comparison is ordinal.
/// </summary>
public sealed class ExcludeGlobTests
{
    private static bool Matches(string pattern, string path) => new HeadProjects.ExcludeGlob(pattern).Matches(path);

    // ---- a literal segment

    [Theory]
    [InlineData("src/a.csproj", "src/a.csproj", true)]
    [InlineData("src/a.csproj", "src/b.csproj", false)]
    [InlineData("src/a.csproj", "src/a.csproj.user", false)]
    public void A_literal_segment_matches_only_its_own_text(string pattern, string path, bool expected)
        => Assert.Equal(expected, Matches(pattern, path));

    // ---- `?`

    [Theory]
    [InlineData("src/?.csproj", "src/a.csproj", true)]
    [InlineData("src/?.csproj", "src/ab.csproj", false)]
    public void A_question_mark_stands_for_one_character(string pattern, string path, bool expected)
        => Assert.Equal(expected, Matches(pattern, path));

    // ---- `*` inside one segment

    [Theory]
    [InlineData("src/*.csproj", "src/a.csproj", true)]
    [InlineData("src/*.csproj", "src/x/a.csproj", false)]
    [InlineData("*", "", true)]
    [InlineData("a*", "a", true)]
    [InlineData("a*b", "axxb", true)]
    [InlineData("a*b", "axxbc", false)]
    [InlineData("a*b*c", "abxbxc", true)]
    [InlineData("*a", "bbb", false)]
    [InlineData("**a", "ba", true)]
    [InlineData("a**", "a", true)]
    public void A_star_runs_inside_one_segment(string pattern, string path, bool expected)
        => Assert.Equal(expected, Matches(pattern, path));

    // ---- the case

    [Theory]
    [InlineData("Src/*.csproj", "src/a.csproj", false)]
    [InlineData("src/*.csproj", "Src/a.csproj", false)]
    public void A_segment_is_compared_ordinally(string pattern, string path, bool expected)
        => Assert.Equal(expected, Matches(pattern, path));

    // ---- `**`

    [Theory]
    [InlineData("fixtures/**", "fixtures/a/b/c.csproj", true)]
    [InlineData("fixtures/**", "fixtures", true)]
    [InlineData("**/a.csproj", "a.csproj", true)]
    [InlineData("**/a.csproj", "x/y/a.csproj", true)]
    [InlineData("src/**/obj/*.props", "src/a/b/obj/x.props", true)]
    [InlineData("src/**/obj/*.props", "src/a/b/x.props", false)]
    [InlineData("**", "anything/at/all", true)]
    public void A_double_star_stands_for_any_number_of_segments(string pattern, string path, bool expected)
        => Assert.Equal(expected, Matches(pattern, path));

    // ---- two double stars in a row

    [Theory]
    [InlineData("**/**", "a/b/c", true)]
    [InlineData("**/**/a.csproj", "x/y", false)]
    public void Two_double_stars_in_a_row_answer_the_same_state_once(string pattern, string path, bool expected)
        => Assert.Equal(expected, Matches(pattern, path));

    // ---- a pattern and a path of another length

    [Theory]
    [InlineData("a/b/c", "a/b", false)]
    [InlineData("a/b", "a/b/c", false)]
    public void A_pattern_and_a_path_need_the_same_number_of_segments(string pattern, string path, bool expected)
        => Assert.Equal(expected, Matches(pattern, path));

    // ---- a pattern that cannot blow the matcher up

    [Fact]
    public void A_pattern_of_many_stars_says_no_and_answers_fast()
    {
        string path = new('a', 200);

        Assert.False(Matches("*a*a*a*a*a*a*a*b", path));
    }

    // ---- the scratch the matcher reuses across the calls of one walk

    [Fact]
    public void One_glob_answers_several_calls_in_a_row_without_leaking_the_scratch()
    {
        HeadProjects.ExcludeGlob glob = new("src/**/a*.csproj");

        Assert.True(glob.Matches("src/a/a.csproj"));
        Assert.False(glob.Matches("src/a/b.csproj"));
        Assert.True(glob.Matches("src/x/y/a1.csproj"));
        Assert.False(glob.Matches("other/x/y/a1.csproj"));
        Assert.True(glob.Matches("src/a/a.csproj"));
    }

    [Fact]
    public void The_scratch_grows_on_a_longer_path_and_a_shorter_one_after_it_still_answers()
    {
        HeadProjects.ExcludeGlob glob = new("**/*.csproj");

        Assert.True(glob.Matches("a.csproj"));
        Assert.True(glob.Matches("a/b/c/d/e/f/g.csproj"));
        Assert.False(glob.Matches("a/b/c/d/e/f/g.txt"));
        Assert.True(glob.Matches("h.csproj"));
        Assert.False(glob.Matches("h.txt"));
    }

    [Fact]
    public void A_path_of_more_segments_than_the_pattern_still_answers_after_a_shorter_one()
    {
        HeadProjects.ExcludeGlob glob = new("a/b/c");

        Assert.True(glob.Matches("a/b/c"));
        Assert.False(glob.Matches("a/b"));
        Assert.False(glob.Matches("a/b/c/d"));
        Assert.True(glob.Matches("a/b/c"));
    }
}
