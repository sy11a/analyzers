using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The glob of a path (0010 R-050, R-051, R-053): <c>**/</c> is zero or more directories, <c>*</c> and <c>?</c> never cross a
/// separator, a glob without a slash names the root only, regex characters are literal and the match is case-sensitive.
/// </summary>
public sealed class PathGlobTests
{
    // The corpus of the house glob, shared by the git gate's face and the shared matcher it forwards to (Sy11a.Gate.PathGlob,
    // moved down for the opsec gate's allowPaths, case 0013 R-030): both must answer every row alike.
    public static TheoryData<string, string, bool> WholePathRows { get; } = new()
    {
        { "**/*.md", "a.md", true },
        { "**/*.md", "x/y/a.md", true },
        { "**/*.md", "x/a.txt", false },
        { "**/tests/**", "tests/a.cs", true },
        { "**/tests/**", "src/tests/deep/a.cs", true },
        { "docs/**", "docs/a.md", true },
        { "docs/**", "docs/x/y/a.md", true },
        { "docs/**", "other/docs/a.md", false },
        { "docs/**", "docs", false },
        { "*.md", "a.md", true },
        { "*.md", "x/a.md", false },
        { "a?c", "abc", true },
        { "a?c", "a/c", false },
        { "a?c", "ac", false },
        { "src/*/a.cs", "src/x/a.cs", true },
        { "src/*/a.cs", "src/x/y/a.cs", false },
        { "LICENSE*", "LICENSE.md", true },
        { "LICENSE*", "LICENSE", true },
        { "LICENSE*", "docs/LICENSE", false },
        { "global.json", "global.json", true },
        { "global.json", "x/global.json", false },
        { "a+b.md", "a+b.md", true },
        { "a+b.md", "aab.md", false },
        { "(x).md", "(x).md", true },
        { "(x).md", "x.md", false },
        { "a.md", "aXmd", false },
        { "[a].md", "[a].md", true },
        { "[a].md", "a.md", false },
        { "README.md", "readme.md", false },
        { "**/*.MD", "a.md", false },
        { "**/*.md", "x/y/a.md.bak", false },
    };

    [Theory]
    [MemberData(nameof(WholePathRows))]
    public void A_glob_is_read_against_the_whole_path(string glob, string path, bool expected)
        => Assert.Equal(expected, PathGlob.IsMatch(glob, path));

    [Theory]
    [MemberData(nameof(WholePathRows))]
    public void The_shared_matcher_gives_the_same_answer_as_the_git_gates_face(string glob, string path, bool expected)
    {
        Assert.Equal(expected, Sy11a.Gate.PathGlob.IsMatch(glob, path));
        Assert.Equal(PathGlob.IsMatch(glob, path), Sy11a.Gate.PathGlob.IsMatch(glob, path));
    }

    [Fact]
    public void A_null_argument_is_refused()
    {
        _ = Assert.Throws<ArgumentNullException>(static () => PathGlob.IsMatch(null!, "a"));
        _ = Assert.Throws<ArgumentNullException>(static () => PathGlob.IsMatch("a", null!));
    }

    [Fact]
    public void Asking_again_gives_the_same_answer()
    {
        Assert.True(PathGlob.IsMatch("**/*.cs", "a/b.cs"));
        Assert.True(PathGlob.IsMatch("**/*.cs", "a/b.cs"));
        Assert.False(PathGlob.IsMatch("**/*.cs", "a/b.md"));
    }

    [Theory]
    [InlineData("./x", "x", true)]
    [InlineData("/x", "x", true)]
    [InlineData("x", "x", true)]
    [InlineData("./x", "sub/x", false)]
    [InlineData("docs/**", "docs/a/b.md", true)]
    [InlineData("docs/**", "src/a.md", false)]
    public void AnyMatch_reads_a_leading_root_marker_as_the_repository_root(string glob, string path, bool expected)
        => Assert.Equal(expected, PathGlob.AnyMatch([glob], path));

    [Theory]
    [InlineData("./x", "x")]
    [InlineData("/x", "x")]
    [InlineData("x", "x")]
    [InlineData("./docs/**", "docs/a.md")]
    public void The_shared_matcher_reads_a_root_marker_like_the_git_gates_face(string glob, string path)
    {
        Assert.Equal(PathGlob.AnyMatch([glob], path), Sy11a.Gate.PathGlob.AnyMatch([glob], path));
        Assert.Equal(PathGlob.FromRoot(glob), Sy11a.Gate.PathGlob.FromRoot(glob));
    }

    [Fact]
    public void The_shared_matcher_refuses_a_null_argument_like_the_git_gates_face()
    {
        _ = Assert.Throws<ArgumentNullException>(static () => Sy11a.Gate.PathGlob.IsMatch(null!, "a"));
        _ = Assert.Throws<ArgumentNullException>(static () => Sy11a.Gate.PathGlob.IsMatch("a", null!));
    }

    [Fact]
    public void AnyMatch_is_true_when_one_of_several_globs_matches()
        => Assert.True(PathGlob.AnyMatch(["a/**", "./b.txt", "*.props"], "b.txt"));

    [Fact]
    public void AnyMatch_of_an_empty_list_is_false()
        => Assert.False(PathGlob.AnyMatch([], "x"));

    [Fact]
    public void AnyMatch_refuses_a_null_argument()
    {
        _ = Assert.Throws<ArgumentNullException>(static () => PathGlob.AnyMatch(null!, "a"));
        _ = Assert.Throws<ArgumentNullException>(static () => PathGlob.AnyMatch(["a"], null!));
    }
}
