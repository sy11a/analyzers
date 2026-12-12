namespace Sy11a.Arch.Cli;

// The last N non-empty lines of a captured process output, for tool-problem and
// finding messages.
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
}