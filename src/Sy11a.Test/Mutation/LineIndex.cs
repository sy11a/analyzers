namespace Sy11a.Test.Mutation;

// One pass over a file's text: the offset of the first character of each
// line (0-based) and the length of its content. Lines split on `\n`; a
// `\r` immediately before the `\n` is part of the line's content (it
// counts in `LineLength`). A trailing line without a break still has its
// content length recorded. Internal to `MutateRanges`; T46 sees it
// through `MutateRanges.ComputeOffsets`.
internal sealed class LineIndex
{
    private readonly int[] _starts;
    private readonly int[] _lengths;

    private LineIndex(int[] starts, int[] lengths)
    {
        _starts = starts;
        _lengths = lengths;
    }

    public int LineCount => _starts.Length;

    public int LineStart(int lineIndex) => _starts[lineIndex];

    public int LineLength(int lineIndex) => _lengths[lineIndex];

    public static LineIndex Build(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        List<int> starts = [];
        List<int> lengths = [];
        int cursor = 0;
        while (cursor <= text.Length)
        {
            int lineStart = cursor;
            int lineEnd = text.IndexOf('\n', cursor, StringComparison.Ordinal);
            if (lineEnd < 0)
            {
                lengths.Add(text.Length - lineStart);
                starts.Add(lineStart);
                break;
            }

            starts.Add(lineStart);
            lengths.Add(lineEnd - lineStart);
            cursor = lineEnd + 1;
        }

        return new LineIndex([.. starts], [.. lengths]);
    }
}
