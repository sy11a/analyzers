namespace Sy11a.Gate.Tests;

// The path and pattern helpers the declared repository reads share (#1233): the lexical repository-relative form of a pattern, the segment match
// with a wildcard on either side, the declaration spelled against the project directory, and the property value's pattern list. Every row fails on the
// base commit, where the helpers do not exist (the project does not compile there).
public sealed class DeclaredReadPatternTests
{
    private const string Root = "/repo";

    [Theory]
    [InlineData("/repo/src/*/Cli/CliRoot.cs", "src/*/Cli/CliRoot.cs")]
    [InlineData("/repo/tests/A/../../src/*/Cli/CliRoot.cs", "src/*/Cli/CliRoot.cs")]
    [InlineData("/repo/./catalog/*", "catalog/*")]
    public void ToRepoRelativePattern_CollapsesDotSegmentsLexicallyAndDropsTheRoot(string path, string expected)
        => Assert.Equal(expected, PathHelper.ToRepoRelativePattern(path, Root));

    [Fact]
    public void ToRepoRelativeDeclaration_AnAbsolutePathStaysAndARelativeOneIsSpelledAgainstTheProjectDirectory()
    {
        const string project = "/repo/tests/A.Tests/A.Tests.csproj";

        Assert.Equal("catalog/rules.json", PathHelper.ToRepoRelativeDeclaration("/repo/catalog/rules.json", project, Root));
        Assert.Equal("catalog/rules.json", PathHelper.ToRepoRelativeDeclaration("../../catalog/rules.json", project, Root));
        Assert.Equal("src/*/Cli/CliRoot.cs", PathHelper.ToRepoRelativeDeclaration("../../src/*/Cli/CliRoot.cs", project, Root));
    }

    // A declaration outside the repository names no repository file.
    [Fact]
    public void ToRepoRelativeDeclaration_APathOutsideTheRepository_IsEmpty()
        => Assert.Equal(string.Empty, PathHelper.ToRepoRelativeDeclaration("/elsewhere/x.json", "/repo/tests/A.Tests/A.Tests.csproj", Root));

    [Theory]
    [InlineData("*", "rules.json", true)]
    [InlineData("*.json", "rules.json", true)]
    [InlineData("*Command.cs", "CheckCommand.cs", true)]
    [InlineData("*.json", "rules.md", false)]
    [InlineData("rules.json", "Rules.json", false)]
    [InlineData("rule?.json", "rules.json", true)]
    public void MatchesSegment_IsTheSimpleExpressionMatchAndOrdinal(string pattern, string name, bool expected)
        => Assert.Equal(expected, PathHelper.MatchesSegment(pattern, name));

    // A wildcard on either side matches the other side.
    [Fact]
    public void SegmentsMatch_AWildcardOnEitherSideMatchesTheOtherSide()
    {
        Assert.True(PathHelper.SegmentsMatch("*", "rules.json"));
        Assert.True(PathHelper.SegmentsMatch("rules.json", "*"));
        Assert.True(PathHelper.SegmentsMatch("*.json", "a.json"));
        Assert.False(PathHelper.SegmentsMatch("*.json", "a.md"));
    }

    [Fact]
    public void Split_ResolvesTheProjectDirectoryAndSkipsEmptyEntries()
    {
        IReadOnlyList<string> patterns = ProjectItemPatterns.Split(
            "$(MSBuildThisFileDirectory)../../src/*/Cli/CliRoot.cs;;  ../../catalog/* ;",
            "/repo/tests/A.Tests/A.Tests.csproj");

        Assert.Equal(["/repo/tests/A.Tests/../../src/*/Cli/CliRoot.cs", "../../catalog/*"], patterns, StringComparer.Ordinal);
    }

    [Fact]
    public void Resolve_ReplacesBothDirectoryPropertiesAndLeavesOthers()
    {
        const string project = "/repo/tests/A.Tests/A.Tests.csproj";

        Assert.Equal("/repo/tests/A.Tests/x.json", ProjectItemPatterns.Resolve("$(MSBuildProjectDirectory)x.json", project));
        Assert.Equal("$(Other)/x.json", ProjectItemPatterns.Resolve(" $(Other)/x.json ", project));
    }

    [Fact]
    public void PatternsProperty_IsTheNameTheTargetsWrite()
        => Assert.Equal("Sy11aTestRepositoryReadPatterns", ProjectItemPatterns.PatternsProperty);
}
