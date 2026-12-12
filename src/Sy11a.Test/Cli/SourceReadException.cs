namespace Sy11a.Test.Cli;

// `ProductionSources` throws on an unreadable file or directory;
// the selection step maps it to a labelled stderr line and exit 2.
internal sealed class SourceReadException : Exception
{
    public SourceReadException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
