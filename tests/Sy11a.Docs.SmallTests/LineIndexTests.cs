using System.Globalization;
using Sy11a.Docs.Markdown;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The line index of a text (#759): the line (from zero) and the column (from one) of an offset, which must be what a scan of the text
/// from its start gives for every offset, inside the text or not.
/// </summary>
public sealed class LineIndexTests
{
    // A text, an offset, and the line and column of the offset.
    public static TheoryData<string, int, int, int> Positions { get; } = new()
    {
        { string.Empty, 0, 0, 1 },
        { string.Empty, 3, 0, 4 },
        { string.Empty, -1, 0, 0 },
        { "abc", 0, 0, 1 },
        { "abc", -2, 0, -1 },
        { "abc", 2, 0, 3 },
        { "abc", 3, 0, 4 },
        { "abc", 9, 0, 10 },
        { "ab\ncd", 1, 0, 2 },
        { "ab\ncd", 2, 0, 3 },
        { "ab\ncd", 3, 1, 1 },
        { "ab\ncd", 4, 1, 2 },
        { "ab\ncd", 5, 1, 3 },
        { "ab\ncd", 8, 1, 6 },
        { "ab\r\ncd", 2, 0, 3 },
        { "ab\r\ncd", 3, 0, 4 },
        { "ab\r\ncd", 4, 1, 1 },
        // A lone CR ends a line (#776); a CR LF pair is one line end.
        { "ab\rcd", 2, 0, 3 },
        { "ab\rcd", 3, 1, 1 },
        { "ab\rcd", 4, 1, 2 },
        { "a\rb\r\nc", 0, 0, 1 },
        { "a\rb\r\nc", 2, 1, 1 },
        { "a\rb\r\nc", 3, 1, 2 },
        { "a\rb\r\nc", 4, 1, 3 },
        { "a\rb\r\nc", 5, 2, 1 },
        { "a\rb\r\nc\nd", 5, 2, 1 },
        { "a\rb\r\nc\nd", 6, 2, 2 },
        { "a\rb\r\nc\nd", 7, 3, 1 },
        { "a\rb\r\nc\nd", 8, 3, 2 },
        { "a\rb\rc\rd", 2, 1, 1 },
        { "a\rb\rc\rd", 4, 2, 1 },
        { "a\rb\rc\rd", 6, 3, 1 },
        { "a\r\rb", 2, 1, 1 },
        { "a\r\rb", 3, 2, 1 },
        // A lone CR at the very end of the text ends a line and starts an empty last one (alone, doubled, after text or after a CR LF pair); a CR LF at the end is one line ending ("\r\n", "a\r\n").
        { "ab\r", 2, 0, 3 },
        { "ab\r", 3, 1, 1 },
        { "ab\r", 4, 1, 2 },
        { "\r", 0, 0, 1 },
        { "\r", 1, 1, 1 },
        { "\r\r", 1, 1, 1 },
        { "\r\r", 2, 2, 1 },
        { "\r\n", 1, 0, 2 },
        { "\r\n", 2, 1, 1 },
        { "a\r\n", 3, 1, 1 },
        { "a\r\n\r", 3, 1, 1 },
        { "a\r\n\r", 4, 2, 1 },
        { "a\n\nb", 1, 0, 2 },
        { "a\n\nb", 2, 1, 1 },
        { "a\n\nb", 3, 2, 1 },
        { "\nabc", 0, 0, 1 },
        { "\nabc", 1, 1, 1 },
        { "\nabc", 3, 1, 3 },
        { "abc\n", 3, 0, 4 },
        { "abc\n", 4, 1, 1 },
        { "abc\n", 5, 1, 2 },
        { "\n", 0, 0, 1 },
        { "\n", 1, 1, 1 },
        { "\n", 2, 1, 2 },
    };

    private static readonly string[] _mixedTexts = [string.Empty, "\n", "\n\n", "abc", "a\nb", "\r\nab\r\n\r\ncd\r\n", "\nab\n\ncd\n", "x\ty\n  z\n\n", "a\rb\r\nc\r", "\r", "\r\r\n\n\r", "a\rb\r\nc\nd"];

    [Theory]
    [MemberData(nameof(Positions))]
    public void PositionOf_GivesTheLineAndTheColumnOfTheOffset(string text, int offset, int line, int column)
        => Assert.Equal((line, column), new LineIndex(text).PositionOf(offset));

    [Fact]
    public void PositionOf_EqualsAScanOfTheTextFromItsStartForEveryOffset()
    {
        foreach (string text in _mixedTexts)
        {
            LineIndex index = new(text);
            for (int offset = -2; offset <= text.Length + 2; offset++)
            {
                Assert.True(
                    ScanPosition(text, offset) == index.PositionOf(offset),
                    "text " + text.Length.ToString(CultureInfo.InvariantCulture) + " chars, offset " + offset.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    [Fact]
    public void Constructor_RefusesNull()
        => Assert.Throws<ArgumentNullException>(() => new LineIndex(null!));

    // The scan the line index replaces: a line ends at '\n', at "\r\n" or at a lone '\r'.
    private static (int Line, int Column) ScanPosition(string text, int offset)
    {
        int line = 0;
        int lineStart = 0;
        for (int i = 0; i < offset && i < text.Length; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')))
            {
                line++;
                lineStart = i + 1;
            }
        }

        return (line, offset - lineStart + 1);
    }
}
