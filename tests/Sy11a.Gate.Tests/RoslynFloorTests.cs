namespace Sy11a.Gate.Tests;

/// <summary>
/// The Roslyn floor (R-022): how a SARIF tool.driver.version is read, and where it sits against 4.8.0.
/// </summary>
public sealed class RoslynFloorTests
{
    private const string RoslynFiveVersion = "5.0.0";

    [Fact]
    public void TheFloor_IsRoslyn480()
    {
        Assert.Equal(new Version(4, 8, 0), RoslynFloor.Minimum);
        Assert.Equal("4.8.0", RoslynFloor.VersionString, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("4.14.0-3.25262.10 (8edf7bf6)", "4.14.0")]
    [InlineData("5.0.0-2.25472.1 (abc)", RoslynFiveVersion)]
    [InlineData("5.0.0 (abc123)", RoslynFiveVersion)]
    [InlineData("4.8", "4.8.0")]
    [InlineData("4.7.0", "4.7.0")]
    [InlineData("4.14.0", "4.14.0")]
    [InlineData("4", "4.0.0")]
    [InlineData("4.8.0.1", "4.8.0.1")]
    [InlineData("4.8.0-preview.1", "4.8.0")]
    [InlineData("4.8..", "4.8.0")]
    public void ParsesTheLeadingVersionRun(string text, string expected)
        => Assert.Equal(Version.Parse(expected), RoslynFloor.Parse(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("v4.8.0")]
    [InlineData(" 4.8.0")]
    [InlineData("(8edf7bf6)")]
    [InlineData(".8")]
    [InlineData("...")]
    public void ReturnsNullWhenThereIsNoLeadingVersion(string? text)
        => Assert.Null(RoslynFloor.Parse(text));

    [Theory]
    [InlineData("4.14.0-3.25262.10 (8edf7bf6)", true)]
    [InlineData("5.0.0-2.25472.1 (abc)", true)]
    [InlineData("5.0.0 (abc123)", true)]
    [InlineData("4.8.0", true)]
    [InlineData("4.8", true)]
    [InlineData("4.8.0-3.23475.7 (a1b2c3d4)", true)]
    [InlineData("4.7.0", false)]
    [InlineData("4.7.99", false)]
    [InlineData("4.7.0-3.23211.1 (abc)", false)]
    [InlineData("3.11.0", false)]
    public void ComparesAgainstTheFloor(string text, bool atLeastTheFloor)
    {
        Version? parsed = RoslynFloor.Parse(text);

        Assert.NotNull(parsed);
        Assert.Equal(atLeastTheFloor, parsed >= RoslynFloor.Minimum);
    }
}
