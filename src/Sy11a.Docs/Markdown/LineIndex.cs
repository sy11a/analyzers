namespace Sy11a.Docs.Markdown;

// The line index of a text: the starts of the lines of the text, computed
// once, so that a position costs a binary search and not a scan of the text
// (#759).
//
// A line ends at '\n', at '\r\n' or at a lone '\r': the line model of
// CommonMark and of Markdig, so that every fact of a document and the
// frontmatter splitter count their lines the same way (#776, #826).
internal sealed class LineIndex
{
    // The start of every line but the first: the offset right after the line
    // ending that ends the line before it ('\n', '\r\n' or a lone '\r'), in
    // the order of the text.
    private readonly int[] _starts;

    // The index of the text: its line starts, read in one pass.
    public LineIndex(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        List<int> starts = [];
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')))
            {
                starts.Add(i + 1);
            }
        }

        _starts = [.. starts];
    }

    // The line and the column of an offset in the text: the line counts from
    // zero and the column from one, the same as a scan of the text from the
    // start would give them.
    //
    // An offset outside the text is no error: one before the text is on the
    // first line, and one past the text is on the last line.
    public (int Line, int Column) PositionOf(int offset)
    {
        int count = CountAtMost(offset);
        int lineStart = count is 0 ? 0 : _starts[count - 1];

        return (count, offset - lineStart + 1);
    }

    // The number of the line starts that are not past the offset: the upper
    // bound of the offset in the starts, found with a binary search.
    private int CountAtMost(int offset)
    {
        int low = 0;
        int high = _starts.Length;

        while (low < high)
        {
            int middle = low + ((high - low) >> 1);
            if (_starts[middle] <= offset)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }
}
