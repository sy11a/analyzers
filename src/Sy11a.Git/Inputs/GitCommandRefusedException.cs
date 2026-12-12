namespace Sy11a.Git.Inputs;

// The refusal of the read-only guard (R-005): the argument list names a
// command or an option the gate does not run, or a ref that starts with
// a dash, so git is never started with it.
//
// It is a type of its own, so that the reader can tell a refusal from any
// other failure of the shared library: the reader wraps the two in one
// GitReadException, and the caller turns that into a tool problem (the run
// ends with exit 2 and a report) without swallowing every other
// InvalidOperationException.
internal sealed class GitCommandRefusedException : InvalidOperationException
{
    public GitCommandRefusedException(string message)
        : base(message)
    {
    }
}
