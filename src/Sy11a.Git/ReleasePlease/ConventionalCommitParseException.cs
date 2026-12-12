namespace Sy11a.Git.ReleasePlease;

// The error the JavaScript throws: the message of the parser, with the line
// and the column of the token that was not expected.
internal sealed class ConventionalCommitParseException : Exception
{
    public ConventionalCommitParseException(string message)
        : base(message)
    {
    }
}
