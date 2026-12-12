namespace Sy11a.Docs.Rules;

// A pattern of the repository could not be matched or read. The check
// reports it as the SY-PATTERN tool problem, and the run stops with exit 2.
internal sealed class PatternException : Exception
{
    public PatternException()
    {
    }

    public PatternException(string message)
        : base(message)
    {
    }

    public PatternException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
