namespace Sy11a.Git.ReleasePlease;

// A position in the scanned text: the line and the column count from one, the
// offset counts the UTF-16 code units from the start of the text, as the
// JavaScript counts them.
// The position is mutable on purpose: the scanner copies it when a node
// starts and rewinds to the very object of the node when it aborts, so the
// start of a node can drift with the scanner, as it does in the JavaScript.
internal sealed record SourcePosition
{
    public SourcePosition(int line, int column, int offset)
    {
        Line = line;
        Column = column;
        Offset = offset;
    }

    public int Line { get; internal set; }

    public int Column { get; internal set; }

    public int Offset { get; internal set; }
}
