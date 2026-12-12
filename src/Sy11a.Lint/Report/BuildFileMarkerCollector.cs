namespace Sy11a.Lint.Report;

// The sink of the index: the element markers of the line being scanned, and
// two facts of the markup the index keeps besides the elements (#1246):
// whether an open tag spells xml:space (a mention in a comment, in a CDATA
// section or in the text is no attribute, and keeps no whitespace), and the
// spans of the comments on each line, so the line search of a value never
// counts an id that only a comment names. Scan sets `Line` before each line
// and calls EndLine after it: a tag or a comment that runs over the line
// break goes on at the start of the next line.
internal sealed class BuildFileMarkerCollector : IBuildFileTokenSink
{
    private const string XmlSpace = "xml:space";

    // The start of the open tag (or the comment) in the current line that
    // has not ended yet; -1 when none is open.
    private int _tagStart = -1;
    private int _commentStart = -1;

    public List<ElementMarker> Current { get; set; } = [];

    // The line being scanned.
    public string Line { get; set; } = string.Empty;

    // The comment spans of the current line, [Start, End), in line order.
    public List<(int Start, int End)> Comments { get; } = [];

    // Whether an open tag of the file spells xml:space.
    public bool TagSpellsXmlSpace { get; private set; }

    public void OnMarker(ElementMarker marker)
    {
        Current.Add(marker);
        _tagStart = marker.IsClose ? _tagStart : marker.Column - 1;
    }

    public void OnToken(BuildFileToken token, int end)
    {
        if (token is BuildFileToken.OpenTagEnd or BuildFileToken.SelfClosingTagEnd)
        {
            CheckTag(end);
        }

        if (token is BuildFileToken.OpenTagEnd or BuildFileToken.SelfClosingTagEnd or BuildFileToken.BrokenTag)
        {
            _tagStart = -1;
        }

        if (token is BuildFileToken.CommentStart)
        {
            _commentStart = end - BuildFileMarkerScanner.CommentOpen.Length;
        }

        if (token is not BuildFileToken.CommentEnd)
        {
            return;
        }

        Comments.Add((Math.Max(_commentStart, 0), end));
        _commentStart = -1;
    }

    public void OnChars(string line, int start, int end, bool cdata)
    {
        // The index places elements only.
    }

    // The end of the current line: an open tag or a comment that runs on is
    // read to the end of this line and goes on from the start of the next.
    public void EndLine()
    {
        CheckTag(Line.Length);
        _tagStart = _tagStart >= 0 ? 0 : -1;
        if (_commentStart < 0)
        {
            return;
        }

        Comments.Add((_commentStart, Line.Length));
        _commentStart = 0;
    }

    private void CheckTag(int end)
    {
        TagSpellsXmlSpace |= _tagStart >= 0 && end > _tagStart
            && Line.AsSpan(_tagStart, Math.Min(end, Line.Length) - _tagStart).Contains(XmlSpace, StringComparison.Ordinal);
    }
}
