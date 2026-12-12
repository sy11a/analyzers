using System.Text;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The shared Markdown helper of the report writers (#763): a cell and a bullet item hold text of the repository,
/// so neither can break its line.
/// </summary>
public sealed class MarkdownTableTests
{
    private const string Hostile = "\n- FORGED\u001b\u202Eb";

    [Fact]
    public void EscapeCell_CleansControlAndBidiCharactersTurnsLineBreaksIntoSpacesAndEscapesPipes()
        => Assert.Equal("a - FORGED??b\\|c", MarkdownTable.EscapeCell("a" + Hostile + "|c"));

    [Fact]
    public void AppendBulletSection_WritesNothingForNoItems()
    {
        StringBuilder sb = new();

        MarkdownTable.AppendBulletSection(sb, "### Notes", []);

        Assert.Empty(sb.ToString());
    }

    [Fact]
    public void AppendBulletSection_ContinuesAMultiLineItemOnAnIndentedCleanedLine()
    {
        StringBuilder sb = new();

        MarkdownTable.AppendBulletSection(sb, "### Notes", ["n" + Hostile, "plain"]);

        const string expected = "\n### Notes\n- n\n    \\- FORGED??b\n- plain\n";
        Assert.Equal(expected, sb.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void AppendBulletSection_WritesAHostileItemAsOneTightBulletAndAnEmptyItemAsEmpty()
    {
        StringBuilder sb = new();

        MarkdownTable.AppendBulletSection(sb, "### Notes", ["# a *b*\n\n  x\n# fake", "\n \n", "- y"]);

        const string expected = "\n### Notes\n- \\# a \\*b\\*\n      x\n    \\# fake\n- (empty)\n- \\- y\n";
        Assert.Equal(expected, sb.ToString().ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData(5, null, 5)]
    [InlineData(5, 3, 3)]
    [InlineData(5, 9, 5)]
    [InlineData(5, 5, 5)]
    public void ShownCount_IsTheCountWithoutALimitAndTheSmallerOfCountAndLimitWithOne(int count, int? limit, int expected)
        => Assert.Equal(expected, MarkdownTable.ShownCount(count, limit));

    [Fact]
    public void Numbers_FormatsEveryValueInOrderWithoutGrouping()
        => Assert.Equal(["0", "1234", "-5"], MarkdownTable.Numbers(0, 1234, -5));

    [Fact]
    public void Numbers_GivesNothingForNoValues()
        => Assert.Empty(MarkdownTable.Numbers());
}
