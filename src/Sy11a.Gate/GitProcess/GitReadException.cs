namespace Sy11a.Gate.GitProcess;

// The failure of one bounded git read (BoundedGit, GitObjects): a git
// that could not start, one that outlived its deadline, an output that
// grew past its cap, a non-zero exit, or an answer that does not parse.
// Every read of an untrusted repository fails closed with it - the gate
// refuses, it never guesses.
//
// The kind says which breach the failure is: the runner sets it on
// every failure it raises, so a caller that words the failure its own
// way (the catalog's fetch says "git fetch timed out after 120 s")
// reads the kind and not the message. A failure that is not a breach of
// the runner - an answer in no known form - carries None.
public sealed class GitReadException : Exception
{
    public GitReadException()
    {
    }

    public GitReadException(string message) : base(message)
    {
    }

    public GitReadException(string message, Exception innerException) : base(message, innerException)
    {
    }

    public GitReadException(GitReadBreachKind kind, string message)
        : base(message)
        => Kind = kind;

    public GitReadException(GitReadBreachKind kind, string message, Exception? innerException)
        : base(message, innerException)
        => Kind = kind;

    // The breach the failure is: the kind the runner raised it with, or
    // None for a failure that is not one of the runner's.
    public GitReadBreachKind Kind { get; }
}
