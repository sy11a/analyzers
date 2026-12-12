using System.Globalization;
using Sy11a.Docs.Markdown;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The hand-written frontmatter splitter of case 0009 R-130: a <c>---</c> block on the first line, CRLF-safe, a byte order mark is not content.
/// </summary>
public sealed class FrontmatterSplitterTests
{
    // The split as one line: "yaml|endLine|body|bodyStartLine", with "-" for no frontmatter (and no end line).
    private static string Describe(SplitDocument split)
    {
        string yaml = split.Frontmatter is null ? "-" : split.Frontmatter.Yaml;
        string end = split.Frontmatter is null ? "-" : split.Frontmatter.EndLine.ToString(CultureInfo.InvariantCulture);
        return string.Join('|', yaml, end, split.Body, split.BodyStartLine.ToString(CultureInfo.InvariantCulture));
    }

    [Theory]
    // No frontmatter: the whole text is the body, from line 1.
    [InlineData("# Title\n", "-|-|# Title\n|1")]
    [InlineData("", "-|-||1")]
    // A block, its YAML without the line endings and the body after the closing marker.
    [InlineData("---\na: 1\n---\nbody\n", "a: 1|3|body\n|4")]
    [InlineData("---\n---\n", "|2||3")]
    [InlineData("---\na: 1\nb: 2\n---\n", "a: 1\nb: 2|4||5")]
    // The closing marker on the last line, with no line ending.
    [InlineData("---\na: 1\n---", "a: 1|3||4")]
    // An opening marker that never closes: no frontmatter, the whole text is the body.
    [InlineData("---\na: 1\n", "-|-|---\na: 1\n|1")]
    [InlineData("---", "-|-|---|1")]
    // CRLF: the YAML has no carriage return, the body keeps its own line endings.
    [InlineData("---\r\na: 1\r\nb: 2\r\n---\r\nbody\r\n", "a: 1\nb: 2|4|body\r\n|5")]
    [InlineData("---\r\n---\r\n", "|2||3")]
    // A lone CR ends a line (#826): in the YAML, the YAML lines are joined with a line feed.
    [InlineData("---\na: 1\rb: 2\n---\nx", "a: 1\nb: 2|4|x|5")]
    [InlineData("---\ra: 1\r---\rbody\r", "a: 1|3|body\r|4")]
    [InlineData("---\ra\r---", "a|3||4")]
    [InlineData("---\ra\r---\r", "a|3||4")]
    [InlineData("---\r\r---\r", "|3||4")]
    [InlineData("---\na: 1\r---\n", "a: 1|3||4")]
    // Mixed line endings; the body keeps its own.
    [InlineData("---\r\na: 1\rb: 2\n---\rx\r\ny\rz", "a: 1\nb: 2|4|x\r\ny\rz|5")]
    [InlineData("---\n\r\n\r---\r\n", "\n|4||5")]
    // A closing marker followed by a lone CR at the very end of the text; an opening marker alone.
    [InlineData("---\na\n---\r", "a|3||4")]
    [InlineData("---\r", "-|-|---\r|1")]
    [InlineData("---\ra\r", "-|-|---\ra\r|1")]
    // A byte order mark is removed, with or without a frontmatter.
    [InlineData("\uFEFF---\na: 1\n---\nx", "a: 1|3|x|4")]
    [InlineData("\uFEFF# Title", "-|-|# Title|1")]
    [InlineData("\uFEFF---\r\na: 1\r\n---\r\nx\r\n", "a: 1|3|x\r\n|4")]
    // A marker may carry trailing spaces and tabs, nothing else.
    [InlineData("--- \t\na: 1\n---  \nx", "a: 1|3|x|4")]
    [InlineData(" ---\na\n---\n", "-|-| ---\na\n---\n|1")]
    [InlineData("----\na\n----\n", "-|-|----\na\n----\n|1")]
    [InlineData("---x\na\n---\n", "-|-|---x\na\n---\n|1")]
    // The block must open on the first line.
    [InlineData("\n---\na: 1\n---\n", "-|-|\n---\na: 1\n---\n|1")]
    // An indented marker inside the YAML does not close the block.
    [InlineData("---\na: |\n  x\n  ---\n---\nb", "a: |\n  x\n  ---|5|b|6")]
    public void Split_GivesTheFrontmatterAndTheBodyWithItsFirstLine(string text, string expected)
        => Assert.Equal(expected, Describe(FrontmatterSplitter.Split(text)));

    [Theory]
    [InlineData("---\na: 1\n---\n")]
    [InlineData("\uFEFF---\r\na: 1\r\n---\r\n")]
    public void Split_TheFrontmatterStartsOnTheFirstLine(string text)
        => Assert.Equal(1, FrontmatterSplitter.Split(text).Frontmatter!.StartLine);

    [Theory]
    [InlineData("---\na: 1\rb: 2\n---\nbody\n")]
    [InlineData("---\ra: 1\r---\rbody\r")]
    [InlineData("---\r\na: 1\rb: 2\n---\r\nx\ry")]
    [InlineData("---\ra\r---\r")]
    public void Split_TheBodyStartLineIsTheLineIndexLineOfTheBodysFirstCharacter(string text)
    {
        SplitDocument split = FrontmatterSplitter.Split(text);
        int bodyOffset = text.Length - split.Body.Length;

        Assert.Equal(new LineIndex(text).PositionOf(bodyOffset).Line + 1, split.BodyStartLine);
    }

    [Fact]
    public void Split_RefusesNull()
        => Assert.Throws<ArgumentNullException>(() => FrontmatterSplitter.Split(null!));
}
