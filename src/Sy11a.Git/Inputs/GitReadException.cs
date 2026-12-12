namespace Sy11a.Git.Inputs;

// The failure of a git the reader could not run, or a git that refused the
// command: the reader wraps the failure of the shared library and the
// refusal of the read-only guard in this one type, so that every caller
// catches one exception and the rules of the gate need not know the shared
// library at all.
//
// The inner exception is kept: it says what the git said and what the guard
// refused. The caller turns the failure into the SYG-GIT problem (R-011):
// the run ends with exit 2 and a report, and it is not a crash.
internal sealed class GitReadException : Exception
{
    public GitReadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
