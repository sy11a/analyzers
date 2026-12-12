using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The shared build-file indexer: the lines an element opens on and the lines inside it, per element name.
/// </summary>
public sealed class BuildFileIndexBuilderTests
{
    private const string Tier = "Sy11aTestTier";

    // A props file whose property group holds the given lines (line 3 on).
    private static string[] PropsWith(params string[] lines) =>
        ["<Project>", "  <PropertyGroup>", .. lines, "  </PropertyGroup>", "</Project>"];

    // An element whose name is the last thing on its line is a legal element MSBuild evaluates. Fails on 922c407c: the
    // name at the end of the line was dropped, so the element was not indexed at all.
    [Theory]
    [InlineData("      >small</Sy11aTestTier>")]
    [InlineData("      Condition=\"'$(Configuration)' == 'Release'\">small</Sy11aTestTier>")]
    public void OpenTagNameAtTheEndOfItsLine_IsIndexedAtThatLine(string rest)
    {
        BuildFileIndex index = BuildFileIndexBuilder.Build(PropsWith("    <Sy11aTestTier", rest));

        Assert.Equal([3], index.ElementOpenLines[Tier]);
        Assert.Equal([3, 4], index.InsideLines[Tier]);
    }

    // Pin: a close tag whose name is the last thing on its line closes the element (the close path was unchanged).
    [Fact]
    public void CloseTagNameAtTheEndOfItsLine_ClosesTheElement()
    {
        BuildFileIndex index = BuildFileIndexBuilder.Build(PropsWith(
            "    <Sy11aTestTier>small</Sy11aTestTier",
            "    >",
            "    <Other>x</Other>"));

        Assert.Equal([3], index.ElementOpenLines[Tier]);
        Assert.Equal([3], index.InsideLines[Tier]);
    }

    // Pin: a name continued by a name character is another element.
    [Fact]
    public void LongerNameAtTheEndOfItsLine_IsAnotherElement()
    {
        BuildFileIndex index = BuildFileIndexBuilder.Build(PropsWith("    <Sy11aTestTierX", "      >small</Sy11aTestTierX>"));

        Assert.False(index.ElementOpenLines.ContainsKey(Tier));
        Assert.Equal([3], index.ElementOpenLines["Sy11aTestTierX"]);
    }
}
