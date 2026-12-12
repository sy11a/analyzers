namespace Sy11a.Docs.Markdown;

// The frontmatter splitter of case 0009 R-130: the Markdown parser is
// Markdig with the plain CommonMark pipeline and no extensions, and the
// frontmatter is split by hand, before the YAML of slice 12 is parsed.
//
// The splitter counts lines like `LineIndex`: a line ends at a `\n`, at a
// `\r\n` or at a lone `\r`, so that the line of a body fact agrees with the
// line of the file. A byte order mark is not content: it is removed before
// the first line is read.
internal static class FrontmatterSplitter
{
    // The marker that opens and closes the frontmatter.
    private const string Marker = "---";

    // The byte order mark a file may start with.
    private const char ByteOrderMark = '\uFEFF';

    // The characters that end a line: a line ends at a '\n', at a '\r\n' or
    // at a lone '\r'.
    private static readonly char[] _lineEndings = ['\r', '\n'];

    // The frontmatter of the text and the body that follows it. The
    // frontmatter is null when the text has none: either it does not open
    // with the marker, or the opening marker never closes.
    public static SplitDocument Split(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string content = WithoutByteOrderMark(text);
        if (!TryReadLine(content, 0, out string first, out int afterFirst) || !IsMarker(first))
        {
            return new SplitDocument(Frontmatter: null, content, 1);
        }

        Frontmatter? frontmatter = ReadFrontmatter(content, afterFirst, out int bodyStart);
        if (frontmatter is null)
        {
            // The opening marker never closes: the file has no frontmatter.
            return new SplitDocument(Frontmatter: null, content, 1);
        }

        return new SplitDocument(frontmatter, content[bodyStart..], frontmatter.EndLine + 1);
    }

    // The frontmatter between the opening marker and the closing one: the
    // YAML of the lines between them and the line of the closing marker.
    // Null when the opening marker never closes.
    private static Frontmatter? ReadFrontmatter(string text, int start, out int bodyStart)
    {
        List<string> yaml = [];
        int line = 2;
        bodyStart = text.Length;
        while (TryReadLine(text, start, out string current, out int next))
        {
            if (IsMarker(current))
            {
                bodyStart = next;
                return new Frontmatter(string.Join('\n', yaml), 1, line);
            }

            yaml.Add(current);
            start = next;
            line++;
        }

        return null;
    }

    // The line that starts at `start`, without its line ending, and the
    // offset of the line after it. The splitter counts lines like
    // `LineIndex`: a line ends at a `\n`, at a `\r\n` or at a lone `\r`, so
    // that a body line number agrees with the line of the file.
    private static bool TryReadLine(string text, int start, out string content, out int next)
    {
        if (start >= text.Length)
        {
            content = string.Empty;
            next = text.Length;
            return false;
        }

        int lineEnd = text.IndexOfAny(_lineEndings, start);
        if (lineEnd < 0)
        {
            content = text[start..];
            next = text.Length;
            return true;
        }

        content = text[start..lineEnd];

        // A `\r\n` is one line ending, so the next line starts two
        // characters further on than a lone `\r` or a lone `\n`.
        bool crLf = text[lineEnd] == '\r' && lineEnd + 1 < text.Length && text[lineEnd + 1] == '\n';
        next = lineEnd + (crLf ? 2 : 1);

        return true;
    }

    // The text without a leading byte order mark: the mark is never
    // content, so it is never a character of the first line.
    private static string WithoutByteOrderMark(string text)
    {
        if (text.Length > 0 && text[0] == ByteOrderMark)
        {
            return text[1..];
        }

        return text;
    }

    // A marker line is the marker itself; trailing spaces and tabs are
    // allowed, and nothing else is.
    private static bool IsMarker(string line) => line.TrimEnd(' ', '\t') == Marker;
}
