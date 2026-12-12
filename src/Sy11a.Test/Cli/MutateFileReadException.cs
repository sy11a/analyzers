namespace Sy11a.Test.Cli;

// Thrown by `MutateCommand` when a changed file needed to build the
// `--mutate` patterns cannot be read (I/O, unauthorized access) or
// carries a line range that is out of the head file's bounds. The
// exception is caught inside `RunOnePairAsync`, the message is
// written to stderr with the `sy11a-test:` prefix, and the run
// becomes a tool failure (exit 2). The exception never escapes the
// `mutate` pipeline; the orchestrator turns the throw into a
// labelled stderr line, not a propagated stack trace.
internal sealed class MutateFileReadException : Exception
{
    public MutateFileReadException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
