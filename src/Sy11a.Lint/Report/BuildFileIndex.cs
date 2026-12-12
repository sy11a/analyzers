namespace Sy11a.Lint.Report;

internal sealed record BuildFileIndex
{
    public required IReadOnlyDictionary<string, IReadOnlyList<int>> ElementOpenLines { get; init; }

    // Every open tag of an element in file order, with its line and the column of its '<': a line that holds two
    // open tags of one element is listed twice, once per tag.
    public required IReadOnlyDictionary<string, IReadOnlyList<(int Line, int Column)>> ElementOpens { get; init; }

    public required IReadOnlyDictionary<string, IReadOnlyList<int>> InsideLines { get; init; }

    public IReadOnlyDictionary<string, IReadOnlyList<(int OpenLine, int OpenColumn, int? CloseLine, int? CloseColumn)>> ElementSpans { get; init; } =
        new Dictionary<string, IReadOnlyList<(int OpenLine, int OpenColumn, int? CloseLine, int? CloseColumn)>>(StringComparer.OrdinalIgnoreCase);

    // Whether "xml:space" is spelled in an open tag of the file. MSBuild accepts the attribute on <Project> only, and
    // xml:space="preserve" there keeps the whitespace-only text nodes the XML reader otherwise drops; the text scan
    // does not read attributes, so a file that spells it leaves every value that loses such a node unknown. A
    // mention in a comment, a CDATA section or the text is no attribute and counts for nothing (#1246).
    public required bool MentionsXmlSpace { get; init; }

    // The comment spans of every line that holds one, by line number: [Start, End) in the line. The line search of
    // a value blanks them, so an id that only a comment names is never listed (#1246).
    public IReadOnlyDictionary<int, IReadOnlyList<(int Start, int End)>> CommentSpans { get; init; } =
        new Dictionary<int, IReadOnlyList<(int Start, int End)>>();
}
