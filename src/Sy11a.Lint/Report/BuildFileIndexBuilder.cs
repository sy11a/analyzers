namespace Sy11a.Lint.Report;

internal static class BuildFileIndexBuilder
{
    public static BuildFileIndex Build(string[] lines)
    {
        Dictionary<int, IReadOnlyList<(int Start, int End)>> comments = [];
        List<ElementMarker>[] markers = BuildFileMarkerScanner.Scan(lines, comments, out bool tagSpellsXmlSpace);
        HashSet<string> openNames = CollectOpenNames(markers);
        Dictionary<string, List<int>> elementOpenLines = [with(StringComparer.OrdinalIgnoreCase)];
        Dictionary<string, List<(int Line, int Column)>> elementOpens = [with(StringComparer.OrdinalIgnoreCase)];
        Dictionary<string, List<int>> insideLines = [with(StringComparer.OrdinalIgnoreCase)];
        Dictionary<string, List<(int OpenLine, int OpenColumn, int? CloseLine, int? CloseColumn)>> elementSpans =
            [with(StringComparer.OrdinalIgnoreCase)];

        foreach (string name in openNames)
        {
            List<(int Line, int Column)> opens = [];
            List<(int OpenLine, int OpenColumn, int? CloseLine, int? CloseColumn)> spans = [];
            (elementOpenLines[name], insideLines[name]) = BuildFor(markers, name, opens, spans);
            elementOpens[name] = opens;
            elementSpans[name] = spans;
        }

        return new BuildFileIndex
        {
            ElementOpenLines = ToReadOnly(elementOpenLines),
            ElementOpens = ToReadOnly(elementOpens),
            InsideLines = ToReadOnly(insideLines),
            ElementSpans = ToReadOnly(elementSpans),
            MentionsXmlSpace = tagSpellsXmlSpace,
            CommentSpans = comments,
        };
    }

    private static HashSet<string> CollectOpenNames(List<ElementMarker>[] markers)
    {
        HashSet<string> names = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (List<ElementMarker> lineMarkers in markers)
        {
            foreach (ElementMarker marker in lineMarkers)
            {
                if (!marker.IsClose)
                {
                    _ = names.Add(marker.Name);
                }
            }
        }

        return names;
    }

    // The lines the element opens on and the lines inside it. The depth never
    // goes below zero: a stray close tag does not hide the next element's
    // inside lines.
    private static (List<int> OpenLines, List<int> InsideLines) BuildFor(List<ElementMarker>[] markers, string name,
        List<(int Line, int Column)> opens,
        List<(int OpenLine, int OpenColumn, int? CloseLine, int? CloseColumn)> spans)
    {
        List<int> openLines = [];
        List<int> insides = [];
        Stack<int> pending = [];
        int depth = 0;
        for (int i = 0; i < markers.Length; i++)
        {
            int before = opens.Count;
            int closeCount = CollectMarkers(markers[i], name, i + 1, opens, spans, pending);
            int openCount = opens.Count - before;
            if (depth > 0 || openCount > 0)
            {
                insides.Add(i + 1);
            }

            if (openCount > 0)
            {
                openLines.Add(i + 1);
            }

            depth = Math.Max(0, depth + openCount - closeCount);
        }

        return (openLines, insides);
    }

    // Adds every open tag of the element on the line to `opens` and returns
    // the number of close tags (a self-closing tag counts as both).
    private static int CollectMarkers(List<ElementMarker> lineMarkers, string name, int lineNumber,
        List<(int Line, int Column)> opens,
        List<(int OpenLine, int OpenColumn, int? CloseLine, int? CloseColumn)> spans, Stack<int> pending)
    {
        int closes = 0;
        foreach (ElementMarker marker in lineMarkers)
        {
            if (!string.Equals(marker.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!marker.IsClose)
            {
                opens.Add((lineNumber, marker.Column));
                if (marker.IsSelfClosing)
                {
                    closes++;
                    spans.Add((lineNumber, marker.Column, lineNumber, marker.Column));
                }
                else
                {
                    spans.Add((lineNumber, marker.Column, null, null));
                    pending.Push(spans.Count - 1);
                }

                continue;
            }

            closes++;
            if (pending.TryPop(out int spanIndex))
            {
                spans[spanIndex] = (spans[spanIndex].OpenLine, spans[spanIndex].OpenColumn, lineNumber, marker.Column);
            }
        }

        return closes;
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<T>> ToReadOnly<T>(Dictionary<string, List<T>> source)
    {
        Dictionary<string, IReadOnlyList<T>> result = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (KeyValuePair<string, List<T>> entry in source)
        {
            result[entry.Key] = entry.Value;
        }

        return result;
    }
}
