using System.Diagnostics;

namespace Sy11a.Gate;

// The bounded runner of a child the gate starts that is not a git: the
// gh reader of sy11a-git is one, and until it had a runner of its own
// it read the child's answer with a loop of its own - no cap, no pump
// and a kill of the process alone.
//
// The core is the gate's own (BoundedChildCore, in the GitProcess
// layer): the start, the two pumps, the wait under the deadline and the
// tree kill, with the guarantees the git runner has always had - the
// output past its cap is refused and not truncated, the deadline is
// one for the whole run, and the tree is killed when the run passes it
// or the caller cancels. This is the face of that core for the callers
// whose layer may use the Gate component but not the GitProcess
// namespace (SYA0001, tool-layering: the gh reader's layer is one of
// them) - and it is public, because no InternalsVisibleTo grant
// reaches sy11a-git.
//
// The start info is the caller's own: the program it resolved and
// checked, the environment it set, the arguments it put on the list.
// The runner adds the rest - the pumps, the caps, the deadline and the
// kill - and answers the exit code and the bytes the child wrote, or
// the failure that says why there are none.
public static class BoundedChild
{
    // How long a run gets when the caller passes no deadline of its
    // own: the same half a minute the git runner allows - the reads
    // that use this runner are local and small.
    private static readonly TimeSpan _defaultDeadline = TimeSpan.FromSeconds(30);

    // One bounded run of a child the caller has prepared: the start
    // info is the caller's own (the program it resolved, the
    // environment it set, the arguments it put on the list), and the
    // runner adds the rest - the pumps, the caps, the deadline and the
    // kill. The caps are the caller's: an answer past the cap of its
    // stdout, or past the cap of its error output, is refused and not
    // truncated, so a caller never reads half an answer as a whole one.
    // The deadline is the caller's too, and a run past it is killed -
    // the tree, not the process alone - and refused.
    public static async Task<Run> RunAsync(
        ProcessStartInfo startInfo,
        long cap,
        long stderrCap,
        TimeSpan? deadline,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        if (cap <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cap), cap, "the output cap must be positive");
        }

        if (stderrCap <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(stderrCap), stderrCap, "the error output cap must be positive");
        }

        TimeSpan limit = deadline ?? _defaultDeadline;
        if (limit <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(deadline), limit, "the deadline must be positive");
        }

        GitProcess.BoundedChildCore.ChildRunOptions options = new(
            startInfo,
            CommandText(startInfo),
            ChildName(startInfo),
            cap,
            stderrCap,
            stderrCap,
            limit);

        GitProcess.BoundedChildCore.ChildRun run = await GitProcess.BoundedChildCore
            .RunAsync(options, ct).ConfigureAwait(false);
        return new Run(
            run.ExitCode,
            run.Output,
            run.ErrorOutput,
            run.Failure is null ? null : new Failure(KindOf(run.Failure.Kind), run.Failure.Message, run.Failure.Error));
    }

    // What one bounded run answered: the exit code and both streams as
    // the bytes the child wrote them - stdout whole inside its cap,
    // stderr its first bytes - or the failure that says why there is
    // no answer. There is no truncation note here: the cap of the
    // error output is also its ceiling, so an error output past it is
    // a refusal and not a cut answer (the git runner is the other way
    // round - it keeps the first 64 KiB of a chatty stderr and drains
    // the rest - and it says so in its truncation note).
    public sealed record Run
    {
        internal Run(int exitCode, ReadOnlyMemory<byte> output, ReadOnlyMemory<byte> errorOutput, Failure? failure)
        {
            ExitCode = exitCode;
            _output = output;
            _errorOutput = errorOutput;
            Failure = failure;
        }

        private readonly ReadOnlyMemory<byte> _output;
        private readonly ReadOnlyMemory<byte> _errorOutput;

        public int ExitCode { get; }

        // Why the run has no answer; null when it has one.
        public Failure? Failure { get; }

        // The bytes of the stdout, as a caller outside this assembly
        // reads them: a span of the runner's own bytes, never a copy.
        public ReadOnlySpan<byte> OutputBytes() => _output.Span;

        // The bytes of the stderr, as a caller outside this assembly reads
        // them: a span of the runner's own bytes, never a copy.
        public ReadOnlySpan<byte> ErrorBytes() => _errorOutput.Span;
    }

    // Why a run has no answer: the kind names the breach, so a caller
    // can word it its own way (the gh reader's "unavailable") without
    // reading the message; the message is the runner's own wording and
    // the error is the exception behind it, when there is one.
    public sealed record Failure
    {
        internal Failure(FailureKind kind, string message, Exception? error)
        {
            Kind = kind;
            Message = message;
            Error = error;
        }

        public FailureKind Kind { get; }

        public string Message { get; }

        public Exception? Error { get; }
    }

    // What ended a run without an answer. The names are the ones the
    // runner's messages use, so a caller that shows the kind shows
    // what the message says.
    public enum FailureKind
    {
        StartFailed,
        InputCloseFailed,
        TimedOut,
        OutputOverCap,
        ErrorOverCap,
        OutputDidNotClose,
        ReadFailed,
        ReadFaulted,
    }

    // The kind of the core's failure as the kind of this face: the two
    // enums name the same breaches, and the mapping keeps them in step
    // (a kind the core adds without a name here would fall through to
    // the read fault, the one that says the output could not be read).
    private static FailureKind KindOf(GitProcess.BoundedChildCore.ChildFailureKind kind)
    {
        return kind switch
        {
            GitProcess.BoundedChildCore.ChildFailureKind.StartFailed => FailureKind.StartFailed,
            GitProcess.BoundedChildCore.ChildFailureKind.InputCloseFailed => FailureKind.InputCloseFailed,
            GitProcess.BoundedChildCore.ChildFailureKind.TimedOut => FailureKind.TimedOut,
            GitProcess.BoundedChildCore.ChildFailureKind.OutputOverCap => FailureKind.OutputOverCap,
            GitProcess.BoundedChildCore.ChildFailureKind.ErrorOverCap => FailureKind.ErrorOverCap,
            GitProcess.BoundedChildCore.ChildFailureKind.OutputDidNotClose => FailureKind.OutputDidNotClose,
            GitProcess.BoundedChildCore.ChildFailureKind.ReadFailed => FailureKind.ReadFailed,
            _ => FailureKind.ReadFaulted,
        };
    }

    // The command as a failure names it: the program and its arguments,
    // joined the way they ran.
    private static string CommandText(ProcessStartInfo startInfo)
    {
        string name = ChildName(startInfo);
        return startInfo.ArgumentList.Count is 0
            ? name
            : name + " " + string.Join(' ', startInfo.ArgumentList);
    }

    // The name of the program the child is: the file name of the
    // resolved path, which is what a failure names it by ("could not
    // start gh").
    private static string ChildName(ProcessStartInfo startInfo)
    {
        string fileName = startInfo.FileName;
        return string.IsNullOrEmpty(fileName) ? "the child" : Path.GetFileName(fileName);
    }
}
