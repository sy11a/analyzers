using Sy11a.Docs.Rules;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The form <c>&lt;repo&gt;:&lt;path&gt;</c> of a link that names another repository (case 0009 R-032): a name, a ':' and a path that
/// holds a '/' or a '.'.
/// </summary>
public sealed class CrossRepositoryFormTests
{
    [Theory]
    [InlineData("repo:docs/a.md")]
    [InlineData("repo:a.md")]
    [InlineData("sy11a_analyzers:docs/x.md")]
    [InlineData("other-repo:src/")]
    [InlineData("my.repo:a/b")]
    [InlineData("9lives:dir/file")]
    [InlineData("  repo:docs/a.md  ")]
    [InlineData("repo:.hidden")]
    public void IsMatch_RecognisesTheNameOfARepositoryAndAPath(string text)
        => Assert.True(CrossRepositoryForm.IsMatch(text));

    [Theory]
    [InlineData("x.md:12")]
    [InlineData("docs/a.md:3")]
    [InlineData("docs/a.md:3-9")]
    [InlineData("C:/x")]
    [InlineData("c:\\x")]
    [InlineData("http://example.org/a")]
    [InlineData("https://example.org")]
    [InlineData("repo:")]
    [InlineData("repo:word")]
    [InlineData("repo: docs/a.md")]
    [InlineData("repo:docs a/b.md")]
    [InlineData("_repo:a/b")]
    [InlineData("-repo:a/b")]
    [InlineData("a.md")]
    [InlineData("")]
    [InlineData("   ")]
    public void IsMatch_RefusesWhatIsNoRepositoryAndPath(string text)
        => Assert.False(CrossRepositoryForm.IsMatch(text));

    [Fact]
    public void IsMatch_RefusesNull()
        => Assert.Throws<ArgumentNullException>(() => CrossRepositoryForm.IsMatch(null!));
}
