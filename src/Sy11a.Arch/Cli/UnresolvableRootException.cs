using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// Not an IOException on purpose: an unresolvable repository root fails the run closed, and no
// catch of an IO error on the way to Program.ReportUnexpected may swallow it - the exception
// must reach the top and exit 2.
internal sealed class UnresolvableRootException : Exception
{
    public UnresolvableRootException()
    {
    }

    public UnresolvableRootException(string message)
        : base(message)
    {
    }

    public UnresolvableRootException(string message, Exception inner)
        : base(message, inner)
    {
    }

    // The exception of a repository root whose links cannot be resolved: the root as the
    // caller spelled it goes into the message, so the report says which root failed.
    public static UnresolvableRootException For(string root)
        => new($"the repository root {root} cannot be resolved ({PathHelper.UnresolvableReason})");
}
