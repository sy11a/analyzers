using Sy11a.Gate.GitProcess;

namespace Sy11a.Docs.Repository;

// A git call that failed (case 0009 R-005, R-130). The exception carries
// the arguments of the call and what git wrote to stderr, so the caller can
// name the command that failed without running it again.
//
// The kind says which breach the failure is: the kind the gate's bounded
// runner raised the failure with (a start that failed, a deadline, a cap,
// an exit code, a read that failed), or the kind of a failure of this
// client's own making. A caller that words the failure its own way reads
// the kind and not the message.
internal sealed class GitCliException : Exception
{
    public GitCliException(IReadOnlyList<string> arguments, int exitCode, string standardError)
        : base(BuildMessage(arguments, exitCode, standardError))
    {
        Arguments = [.. arguments];
        ExitCode = exitCode;
        StandardError = standardError;
        Kind = GitReadBreachKind.ExitCode;
    }

    public GitCliException(IReadOnlyList<string> arguments, string message, Exception? innerException = null)
        : base(BuildMessage(arguments, message), innerException)
    {
        Arguments = [.. arguments];
        ExitCode = null;
        StandardError = string.Empty;
        Kind = GitReadBreachKind.None;
    }

    public GitCliException(
        IReadOnlyList<string> arguments,
        GitReadBreachKind kind,
        string message,
        Exception? innerException = null)
        : base(BuildMessage(arguments, message), innerException)
    {
        Arguments = [.. arguments];
        ExitCode = null;
        StandardError = string.Empty;
        Kind = kind;
    }

    // The arguments of the call, one by one: the same list that went to git
    // through the ArgumentList, never a joined string.
    public IReadOnlyList<string> Arguments { get; }

    // The exit code of git, or null when git never ran.
    public int? ExitCode { get; }

    // What git wrote to stderr; empty when git never ran.
    public string StandardError { get; }

    // The breach of the read: the kind the runner raised the failure with,
    // or None for a failure that is not a breach of a read (an answer of
    // git in no known form, a root git named that is no root).
    public GitReadBreachKind Kind { get; }

    private static string BuildMessage(IReadOnlyList<string> arguments, int exitCode, string standardError)
    {
        string stderr = string.IsNullOrWhiteSpace(standardError) ? "<empty>" : standardError.Trim();
        return "git " + string.Join(' ', arguments) + " failed (exit " + exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + "): " + stderr;
    }

    private static string BuildMessage(IReadOnlyList<string> arguments, string message)
        => "git " + string.Join(' ', arguments) + ": " + message;
}
