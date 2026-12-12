namespace Sy11a.Git.ReleasePlease;

// The drop of a part of a message the parser could not read: what the
// JavaScript logs as "commit could not be parsed". The part is the piece of
// the message the parser threw on, the error the text of the throw.
internal sealed class ParseDrop
{
    public ParseDrop(string sha, string firstLine, string part, string error)
    {
        Sha = sha;
        FirstLine = firstLine;
        Part = part;
        Error = error;
    }

    // The sha of the commit the part belongs to.
    public string Sha { get; }

    // The first line of the message of the commit.
    public string FirstLine { get; }

    // The part of the message the parser could not read.
    public string Part { get; }

    // The text of the error of the parser.
    public string Error { get; }
}
