namespace Sy11a.Test.Cli;

// The last N non-empty lines of a captured process output, for tool-problem and
// finding messages, optionally prefixed with the first "Exception: " line so
// the named root cause isn't lost when it sits above the tail.
internal static class OutputTail
{
    public static string Tail(string text, int lines)
    {
        IEnumerable<string> tail = text.Split('\n')
            .Select(static l => l.TrimEnd('\r'))
            .Where(static l => !string.IsNullOrWhiteSpace(l))
            .TakeLast(lines);
        return string.Join(Environment.NewLine, tail);
    }

    public static string TailWithFirstException(string text, int lines)
    {
        string[] keptLines = [.. text.Split('\n')
            .Select(static l => l.TrimEnd('\r'))
            .Where(static l => !string.IsNullOrWhiteSpace(l)),
        ];
        string tail = string.Join(Environment.NewLine, keptLines.TakeLast(lines));
        int firstExceptionIndex = Array.FindIndex(keptLines, static l => l.Contains("Exception: ", StringComparison.Ordinal));
        if (firstExceptionIndex < 0 || firstExceptionIndex >= keptLines.Length - lines)
        {
            return tail;
        }
        return string.Join(Environment.NewLine, keptLines[firstExceptionIndex], "...", tail);
    }
}
