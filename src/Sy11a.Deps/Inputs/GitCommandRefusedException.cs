namespace Sy11a.Deps.Inputs;

// The refusal of the read-only guard (case 0011 R-005): the argument list
// names a command the gate does not run, so git is never started with it.
//
// It is a type of its own, so a caller can tell the refusal from any other
// failure of the runner.
internal sealed class GitCommandRefusedException : InvalidOperationException
{
    public GitCommandRefusedException(string message)
        : base(message)
    {
    }
}
