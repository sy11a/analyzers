namespace Sy11a.Lint.Report;

// The markup of a build file, line by line, the way an XML reader sees it: a
// tag inside a comment, a CDATA section, a processing instruction or a
// DOCTYPE is not a tag, and each of them may run over the line break. A
// processing instruction is opaque up to its "?>" (a "<!--" inside it starts
// no comment); a DOCTYPE runs to the '>' after its internal subset, whose
// quoted values, comments and processing instructions are followed. An open
// tag that runs over the line break is followed to its '>' on a later line,
// a '>' inside a quoted attribute value not counting; when it ends in "/>"
// the element closes there, so a self-closing element split across lines
// leaves no element open behind it. What it finds goes to the sink in file
// order: the index and ElementTextReader read the same scan.
internal sealed class BuildFileMarkerScanner
{
    internal const string CommentOpen = "<!--";
    internal const string CommentClose = "-->";
    internal const string CdataOpen = "<![CDATA[";
    internal const string CdataClose = "]]>";
    internal const string PiOpen = "<?";
    internal const string PiClose = "?>";
    internal const string DoctypeOpen = "<!DOCTYPE";

    private readonly IBuildFileTokenSink _sink;
    private Section _section;
    private Section _resume;
    private string _openTagName = string.Empty;
    private bool _inString;
    private char _stringChar;
    private int _subsetDepth;

    public BuildFileMarkerScanner(IBuildFileTokenSink sink) => _sink = sink;

    private enum Section
    {
        Content,
        Comment,
        Cdata,
        Pi,
        Doctype,
        OpenTag,
        CloseTag,
    }

    // Whether the scan stands in character data at the end of the last line:
    // the line break that follows is part of a text run or of a CDATA section.
    public bool InText => _section is Section.Content;

    public bool InCdata => _section is Section.Cdata;

    // The markers of every line, in line order: the state of one line carries
    // into the next.
    public static List<ElementMarker>[] Scan(string[] lines) => Scan(lines, comments: null, out _);

    // The same scan, with the comment spans of every line that holds one
    // (`comments`, by line number, when given) and whether an open tag of
    // the file spells xml:space (BuildFileMarkerCollector).
    public static List<ElementMarker>[] Scan(string[] lines, Dictionary<int, IReadOnlyList<(int Start, int End)>>? comments,
        out bool tagSpellsXmlSpace)
    {
        ArgumentNullException.ThrowIfNull(lines);

        BuildFileMarkerCollector collector = new();
        BuildFileMarkerScanner scanner = new(collector);
        List<ElementMarker>[] markers = new List<ElementMarker>[lines.Length];
        for (int i = 0; i < lines.Length; i++)
        {
            collector.Current = [];
            collector.Line = lines[i];
            collector.Comments.Clear();
            scanner.ScanLine(lines[i], 0);
            collector.EndLine();
            markers[i] = collector.Current;
            if (comments is not null && collector.Comments.Count > 0)
            {
                comments[i + 1] = [.. collector.Comments];
            }
        }

        tagSpellsXmlSpace = collector.TagSpellsXmlSpace;
        return markers;
    }

    // Whether `token` is spelled at `at` in `line`, ordinally.
    internal static bool StartsAt(string line, int at, string token)
        => line.AsSpan(at).StartsWith(token, StringComparison.Ordinal);

    // Scans the line from `start`; the state at its end carries into the
    // next line.
    public void ScanLine(string line, int start)
    {
        int i = start;
        while (i < line.Length)
        {
            i = Step(line, i);
        }
    }

    private int Step(string line, int i)
    {
        return _section switch
        {
            Section.Comment => SkipPast(line, i, CommentClose, BuildFileToken.CommentEnd),
            Section.Pi => SkipPast(line, i, PiClose, BuildFileToken.PiEnd),
            Section.Cdata => ReadCdata(line, i),
            Section.Doctype => ContinueDoctype(line, i),
            Section.OpenTag => ContinueOpenTag(line, i),
            Section.CloseTag => ContinueCloseTag(line, i),
            _ => ReadContent(line, i),
        };
    }

    // The index just past `end`, which ends the comment or the processing
    // instruction; the end of the line when it runs on. The scan goes back
    // to where the comment began: the content or the DOCTYPE's subset.
    private int SkipPast(string line, int i, string end, BuildFileToken token)
    {
        int at = line.IndexOf(end, i, StringComparison.Ordinal);
        if (at < 0)
        {
            return line.Length;
        }

        _section = _resume;
        _sink.OnToken(token, at + end.Length);
        return at + end.Length;
    }

    // The characters of a CDATA section up to its "]]>".
    private int ReadCdata(string line, int i)
    {
        int at = line.IndexOf(CdataClose, i, StringComparison.Ordinal);
        int stop = at < 0 ? line.Length : at;
        if (stop > i)
        {
            _sink.OnChars(line, i, stop, cdata: true);
        }

        if (at < 0)
        {
            return line.Length;
        }

        _section = Section.Content;
        _sink.OnToken(BuildFileToken.CdataEnd, at + CdataClose.Length);
        return at + CdataClose.Length;
    }

    private int ReadContent(string line, int i)
    {
        int open = line.IndexOf('<', i, StringComparison.Ordinal);
        int stop = open < 0 ? line.Length : open;
        if (stop > i)
        {
            _sink.OnChars(line, i, stop, cdata: false);
        }

        return open < 0 ? line.Length : ReadMarkup(line, open);
    }

    private int ReadMarkup(string line, int open)
    {
        if (StartsAt(line, open, CommentOpen))
        {
            return Enter(Section.Comment, BuildFileToken.CommentStart, open + CommentOpen.Length);
        }

        if (StartsAt(line, open, CdataOpen))
        {
            return Enter(Section.Cdata, BuildFileToken.CdataStart, open + CdataOpen.Length);
        }

        if (StartsAt(line, open, PiOpen))
        {
            return Enter(Section.Pi, BuildFileToken.PiStart, open + PiOpen.Length);
        }

        if (StartsAt(line, open, DoctypeOpen))
        {
            _inString = false;
            _subsetDepth = 0;
            return Enter(Section.Doctype, BuildFileToken.DoctypeStart, open + DoctypeOpen.Length);
        }

        return open + 1 < line.Length && line[open + 1] == '/'
            ? ReadCloseTag(line, open)
            : ReadOpenTag(line, open);
    }

    // Enters a comment, CDATA section, processing instruction or DOCTYPE
    // that starts in the content; `next` is the index after its opener.
    private int Enter(Section section, BuildFileToken token, int next)
    {
        _section = section;
        _resume = Section.Content;
        _sink.OnToken(token, next);
        return next;
    }

    // The DOCTYPE up to its closing '>': a '>' inside a quoted value or
    // inside the internal subset ("[...]") does not end it, and a comment or
    // a processing instruction in the subset is skipped like one in the
    // content (the scan comes back here after it).
    private int ContinueDoctype(string line, int i)
    {
        for (int j = i; j < line.Length; j++)
        {
            int next = DoctypeStep(line, j);
            if (next >= 0)
            {
                return next;
            }
        }

        return line.Length;
    }

    // One character of a DOCTYPE: the index to go on from when it leaves the
    // DOCTYPE section (its end, or a comment or processing instruction in
    // the subset), -1 to read the next character.
    private int DoctypeStep(string line, int j)
    {
        char c = line[j];
        if (TrackQuote(c))
        {
            return -1;
        }

        if (_subsetDepth > 0 && (StartsAt(line, j, CommentOpen) || StartsAt(line, j, PiOpen)))
        {
            return EnterFromSubset(line, j);
        }

        _subsetDepth += c switch
        {
            '[' => 1,
            ']' when _subsetDepth > 0 => -1,
            _ => 0,
        };
        return c == '>' && _subsetDepth is 0 ? EndDoctype(j) : -1;
    }

    // Whether the character is part of a quoted value of the DOCTYPE (its
    // quotes included): XML has no escape, the quote that opened the value
    // closes it.
    private bool TrackQuote(char c)
    {
        if (_inString)
        {
            _inString = c != _stringChar;
            return true;
        }

        if (c is not ('"' or '\''))
        {
            return false;
        }

        _inString = true;
        _stringChar = c;
        return true;
    }

    private int EnterFromSubset(string line, int j)
    {
        bool comment = StartsAt(line, j, CommentOpen);
        _section = comment ? Section.Comment : Section.Pi;
        _resume = Section.Doctype;
        int next = j + (comment ? CommentOpen.Length : PiOpen.Length);
        _sink.OnToken(comment ? BuildFileToken.CommentStart : BuildFileToken.PiStart, next);
        return next;
    }

    private int EndDoctype(int j)
    {
        _section = Section.Content;
        _sink.OnToken(BuildFileToken.DoctypeEnd, j + 1);
        return j + 1;
    }

    // A close tag: its marker, then the scan goes on after its '>' (on a
    // later line when the name ends the line). A '<' before the '>' leaves
    // the tag there.
    private int ReadCloseTag(string line, int open)
    {
        if (!TryReadCloseTag(line, open, out ElementMarker close))
        {
            _sink.OnToken(BuildFileToken.BrokenTag, open);
            return NextSearchIndex(line, open);
        }

        _sink.OnMarker(close);
        _section = Section.CloseTag;
        return ContinueCloseTag(line, open + 2);
    }

    private int ContinueCloseTag(string line, int i)
    {
        int tagEnd = line.IndexOf('>', i, StringComparison.Ordinal);
        int nextOpen = line.IndexOf('<', i, StringComparison.Ordinal);
        if (nextOpen >= 0 && (tagEnd < 0 || nextOpen < tagEnd))
        {
            _section = Section.Content;
            return nextOpen;
        }

        if (tagEnd < 0)
        {
            return line.Length;
        }

        _section = Section.Content;
        return tagEnd + 1;
    }

    // An open tag that does not end on its line puts the scanner inside the
    // tag: the rest of the line and the next lines up to the '>' are its
    // attributes, never markers. A '<' never stands inside a tag (nor in an
    // attribute value): one after the name means the tag is broken, and the
    // scan goes on from there.
    private int ReadOpenTag(string line, int open)
    {
        if (!TryReadElementName(line, open, out string name, out int nameEnd))
        {
            _sink.OnToken(BuildFileToken.BrokenTag, open);
            return nameEnd;
        }

        // The '>' is looked for up to the next '<' only (#1246): a '<' never
        // stands inside a tag, so the tag ends before it or is broken there,
        // and a line of N unfinished open tags is read once, not N times.
        _inString = false;
        int nextOpen = line.IndexOf('<', nameEnd, StringComparison.Ordinal);
        int limit = nextOpen < 0 ? line.Length : nextOpen;
        int tagEnd = BuildFileScanner.FindTagEndInLine(line, open, limit, ref _inString, ref _stringChar);
        bool isSelfClosing = tagEnd > open && line[tagEnd - 1] == '/';
        _sink.OnMarker(new ElementMarker(name, IsClose: false, IsSelfClosing: isSelfClosing, open + 1));
        if (tagEnd >= 0)
        {
            _sink.OnToken(isSelfClosing ? BuildFileToken.SelfClosingTagEnd : BuildFileToken.OpenTagEnd, tagEnd + 1);
            return tagEnd + 1;
        }

        if (nextOpen >= 0)
        {
            _sink.OnToken(BuildFileToken.BrokenTag, nextOpen);
            return nextOpen;
        }

        _section = Section.OpenTag;
        _openTagName = name;
        return line.Length;
    }

    // The '>' that ends an open tag begun on an earlier line. A "/>" closes
    // the element there: the close marker sits at the '/'. A '<' before the
    // '>' means the tag never ended: the scan leaves it at the '<'.
    private int ContinueOpenTag(string line, int i)
    {
        int nextOpen = line.IndexOf('<', i, StringComparison.Ordinal);
        int tagEnd = BuildFileScanner.FindTagEndInLine(line, i, nextOpen < 0 ? line.Length : nextOpen, ref _inString, ref _stringChar);
        if (nextOpen >= 0 && (tagEnd < 0 || nextOpen < tagEnd))
        {
            _section = Section.Content;
            _sink.OnToken(BuildFileToken.BrokenTag, nextOpen);
            return nextOpen;
        }

        if (tagEnd < 0)
        {
            return line.Length;
        }

        _section = Section.Content;
        bool isSelfClosing = tagEnd > i && line[tagEnd - 1] == '/';
        if (isSelfClosing)
        {
            _sink.OnMarker(new ElementMarker(_openTagName, IsClose: true, IsSelfClosing: false, tagEnd));
        }

        _sink.OnToken(isSelfClosing ? BuildFileToken.SelfClosingTagEnd : BuildFileToken.OpenTagEnd, tagEnd + 1);
        return tagEnd + 1;
    }

    // The name of the element that opens at `open` and the index just after
    // it. The name ends at the end of the line too: an element whose name is
    // the last thing on its line (<Sy11aTestTier\n  >small</Sy11aTestTier>) is
    // a legal element MSBuild evaluates, and the end of the line terminates
    // the name like whitespace, `>` or `/` does.
    private static bool TryReadElementName(string line, int open, out string name, out int nameEnd)
    {
        int nameStart = open + 1;
        int end = nameStart;
        while (end < line.Length && IsNameChar(line[end]))
        {
            end++;
        }

        if (end == nameStart)
        {
            name = string.Empty;
            nameEnd = open + 1;
            return false;
        }

        if (!BuildFileScanner.IsNameTerminator(line, end))
        {
            name = string.Empty;
            nameEnd = end;
            return false;
        }

        name = line[nameStart..end];
        nameEnd = end;
        return true;
    }

    // The name of a close tag ends at the end of the line too: a close tag
    // whose name is the last thing on its line (</Sy11aTestTier\n  >) is a
    // legal element MSBuild evaluates. The guard below rejects the name only
    // when a character follows it and that character is neither `>` nor
    // whitespace; at the end of the line no character follows, so the name is
    // complete and the close marker is indexed.
    private static bool TryReadCloseTag(string line, int open, out ElementMarker marker)
    {
        int nameStart = open + 2;
        int nameEnd = nameStart;
        while (nameEnd < line.Length && IsNameChar(line[nameEnd]))
        {
            nameEnd++;
        }

        if (nameEnd == nameStart
            || (nameEnd < line.Length && line[nameEnd] is not '>' && !char.IsWhiteSpace(line[nameEnd])))
        {
            marker = default;
            return false;
        }

        marker = new ElementMarker(line[nameStart..nameEnd], IsClose: true, IsSelfClosing: false, open + 1);
        return true;
    }

    private static int NextSearchIndex(string line, int open)
    {
        int nameStart = open + 2;
        int nameEnd = nameStart;
        while (nameEnd < line.Length && IsNameChar(line[nameEnd]))
        {
            nameEnd++;
        }

        return Math.Max(nameEnd, open + 2);
    }

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '-';
}
