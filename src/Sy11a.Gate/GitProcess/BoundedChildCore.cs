using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace Sy11a.Gate.GitProcess;

// The bounded core of every child the gate starts: the start, the two
// pumps, the one wait under the deadline and the tree kill. It is the
// part of the git runner (BoundedGit) that is not about git - the
// process, the pipes, the caps, the deadline and the kill - so that a
// child that is not a git (the gh reader of sy11a-git) runs under the
// same guarantees instead of a second, weaker loop of its own.
//
// The guarantees are the ones of the git runner they come from:
//  - both pipes are pumped from the first moment, so a child that
//    fills a pipe cannot block on it;
//  - the output past its cap, and the error output past its ceiling,
//    are a breach: the tree is killed and the run fails closed;
//  - the deadline is one for the whole run, and the tree is killed
//    when it passes - the tree, not the process alone, so a child with
//    a child of its own does not outlive the run;
//  - a caller's cancellation kills the tree before it propagates.
//
// The wording of a failure is the core's own: the command and the name
// of the child name it ("git status: could not start git: ..."). The
// kind of the failure travels with the message, so a caller that
// words a failure its own way (the gh reader's "unavailable") does not
// have to read the message to know what happened.
internal static class BoundedChildCore
{
    // One pump read: big enough that a pipe fills in few awaited reads,
    // small enough that the chunk past a cap wastes little.
    private const int ChunkBytes = 16 * 1024;

    // How often the wait looks again at the exit, the pumps and the
    // caller's cancellation: the slice that keeps every bounded wait
    // responsive without a busy loop.
    private const int PollMilliseconds = 250;

    // How long a killed child gets to exit before the cancellation or
    // the breach propagates: a kill is asynchronous, and a caller whose
    // cleanup deletes what the child was writing (GitChanges' temp index
    // and its lock) needs the exit first. Past it the cleanup stays
    // best-effort.
    private const int KillWaitMilliseconds = 5000;

    // No failure message carries more than this many characters of
    // untrusted text (m7): a path, a record or a stderr line is capped,
    // so a repository cannot flood a log either.
    private const int MessageCapCharacters = 300;

    // The knobs of one core run: the start info the caller prepared (its
    // program, its environment, its arguments), the command and the name
    // of the child the failures name it by, the caps of the two pipes
    // and the deadline of the run.
    internal sealed record ChildRunOptions(
        ProcessStartInfo StartInfo,
        string Command,
        string ChildName,
        long OutputCap,
        long ErrorCap,
        long ErrorCeiling,
        TimeSpan Deadline)
    {
        // The writer of the child's stdin: null for a run that has
        // nothing to say to its child. A run that has one writes it
        // beside the pumps - the words go to the child while its
        // answers come back - and the pipe is closed when the write
        // ends, so a child that reads its input to the end sees the
        // end of it.
        internal GitStandardInputWriter? StandardInputWriter { get; init; }
    }

    // What one core run answered: the exit code and both streams as the
    // bytes the child wrote them - stdout whole inside its cap, stderr
    // its first ErrorCap bytes (ErrorTruncated: there was more) - or the
    // failure that says why there is no answer.
    //
    // The bytes are the runner's own, not a copy of them: the memory
    // of the pump that collected them, with the length it wrote. A
    // caller that wants an array of its own copies them once. The
    // buffer behind the output is handed over separately (OutputBuffer),
    // and after its take (TakeOutput) the run's Output must not be read
    // any more: the buffer belongs to the caller that took it.
    internal sealed record ChildRun(
        int ExitCode,
        ReadOnlyMemory<byte> Output,
        ReadOnlyMemory<byte> ErrorOutput,
        bool ErrorTruncated,
        ChildFailure? Failure)
    {
        internal static ChildRun Failed(ChildFailure failure) => new(-1, default, default, ErrorTruncated: false, failure);

        // The buffer the output lies in, handed over by the pump that
        // collected it: the buffer of the stream the bytes were written
        // into, which can be larger than the output. Null on a failed
        // run. The holder keeps the single-use flag of the take out of
        // this record, so the mutable flag takes part in neither the
        // record's equality nor its `with` (#1246).
        internal OutputBufferOwner? OutputBuffer { get; init; }

        // The output as one memory of the buffer and the answer's own
        // length, handed over where the bytes lie - no copy of them
        // (#1246, m9): the buffer is the pump's own and can be larger
        // than the answer, so the memory names the answer's exact
        // length however much room the buffer holds behind it. The
        // memory keeps that whole grown buffer alive for as long as a
        // caller holds it - the stream the pump wrote into grew by
        // doubling, so the buffer behind an answer can be near twice
        // its size - which the callers of today (short-lived reads that
        // drop the memory when they are done with it) accept; a future
        // caller that caches what this hands out must copy the bytes
        // (ToArray) before it stores them. Single use: the buffer has
        // one owner, and a second take throws instead of handing the
        // same memory to a second owner. After
        // the take the run's Output must not be read: the buffer now
        // belongs to the caller that took it.
        internal ReadOnlyMemory<byte> TakeOutput()
        {
            return OutputBuffer?.Take(Output.Length)
                ?? throw new InvalidOperationException("the run has no output buffer to take");
        }

        // The single owner of the buffer the output lies in: the take
        // is one Interlocked exchange, so the same memory is never
        // handed to a second owner. A class of its own and not a field
        // of the record, so the mutable flag takes part in neither the
        // record's equality nor `with`.
        internal sealed class OutputBufferOwner(byte[] buffer)
        {
            private readonly byte[] _buffer = buffer;

            private int _taken;

            internal ReadOnlyMemory<byte> Take(int length)
            {
                if (Interlocked.Exchange(ref _taken, 1) is not 0)
                {
                    throw new InvalidOperationException("the output buffer of the run was taken already");
                }

                return _buffer.AsMemory(0, length);
            }
        }
    }

    // Why a run has no answer: the kind names the breach (so a caller
    // can word it its own way), the message is the core's own wording
    // and the error is the exception behind it, when there is one.
    internal sealed record ChildFailure(ChildFailureKind Kind, string Message, Exception? Error);

    // What ended a run without an answer. The names are the ones the
    // git runner's messages have always used, so a caller that shows
    // the kind shows what the message says.
    internal enum ChildFailureKind
    {
        StartFailed,
        InputCloseFailed,
        InputWriteFailed,
        TimedOut,
        OutputOverCap,
        ErrorOverCap,
        OutputDidNotClose,
        ReadFailed,
        ReadFaulted,
    }

    // One child run, whole or not at all: a start that fails, a breach
    // of the deadline or a cap, a pump that fails or a non-zero exit is
    // a failure the caller judges; the only way out with bytes is an
    // exit whose output stayed inside its cap. The caller's token is
    // checked before anything starts (M3), and the collection itself
    // runs on the thread pool (its waits are the synchronous shape
    // DotnetListing uses), so the caller's own thread is never blocked;
    // a cancellation propagates as it is, and a failure of the
    // machinery itself is left to the caller to wrap.
    //
    // The run after its inputs hold: the start, then everything past
    // the start under one guard (M3) - after a successful Start, every
    // exit path that does not return the answer kills the tree, so a
    // child that started is never left running by a cancellation
    // already fired, a Task.Run that never ran, a failure out of
    // Collect or a failure out of the stdin close. Task.Run takes
    // CancellationToken.None on purpose: Collect observes ct itself and
    // kills the tree before the cancellation propagates, while the
    // token at the scheduling would cancel the run before it starts and
    // leave a live child under a disposed Process.
    //
    // A run that has something to say to its child writes it beside the
    // pumps (the InputChannel below): the write runs while the answers
    // come back, and the pipe is closed when the write ends. The write
    // ends with the run - the token is cancelled and the tree dies
    // under it - and the run never waits for a writer that hangs on a
    // pipe the dead child will not read again.
    internal static async Task<ChildRun> RunAsync(ChildRunOptions options, CancellationToken ct)
    {
        using Process process = new() { StartInfo = options.StartInfo };
        ChildFailure? startFailure = Start(process, options);
        if (startFailure is not null)
        {
            return ChildRun.Failed(startFailure);
        }

        // The clock of the run starts here, before the write of the
        // input is invoked: the deadline covers the write too, so a
        // writer that blocks on a pipe the child never reads cannot
        // outrun it. The writer runs off this thread (the InputChannel
        // below), so the pumps start and the deadline runs whatever
        // the writer does.
        Stopwatch clock = Stopwatch.StartNew();

        // The write of the input starts before the guard below: the writer
        // is the caller's own, it writes into the pipe of the child that
        // is already running, and it cannot throw - the write is a task
        // of its own, and the pipe it writes into is the child's. The
        // guard of the tree still holds: the channel is cancelled and
        // disposed with the run, whichever way the run ends.
        using InputChannel? input = options.StandardInputWriter is { } writer
            ? InputChannel.Start(process, writer)
            : null;

        bool answered = false;
        try
        {
            if (input is null)
            {
                ChildFailure? inputFailure = CloseInput(process, options);
                if (inputFailure is not null)
                {
                    return ChildRun.Failed(inputFailure);
                }
            }

            ChildRun answer = await Task.Run(
                () => Collect(process, options, input, clock, ct),
                CancellationToken.None).ConfigureAwait(false);
            if (answer.Failure is not null)
            {
                return answer;
            }

            answered = true;
            return answer;
        }
        finally
        {
            EndWrite(input, answered, process);
        }
    }

    // The same bounded run for a caller whose own face is synchronous
    // and that has nothing to say to its child (the repository-root
    // probe, GitRepositoryRoot.ShowToplevel, #1246 item 4): the same
    // start, the same pumps, caps, deadline and tree kill, collected
    // on the caller's thread - the collection's waits are the
    // synchronous shape already, so nothing waits on a task here. The
    // pipe of the child's stdin is closed right after the start, as for
    // every run without a writer.
    internal static ChildRun Run(ChildRunOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.StandardInputWriter is not null)
        {
            throw new ArgumentException("a synchronous run has no writer of the child's input", nameof(options));
        }

        using Process process = new() { StartInfo = options.StartInfo };
        ChildFailure? startFailure = Start(process, options);
        if (startFailure is not null)
        {
            return ChildRun.Failed(startFailure);
        }

        Stopwatch clock = Stopwatch.StartNew();
        bool answered = false;
        try
        {
            ChildRun answer = CloseInput(process, options) is { } inputFailure
                ? ChildRun.Failed(inputFailure)
                : Collect(process, options, input: null, clock, CancellationToken.None);
            answered = answer.Failure is null;
            return answer;
        }
        finally
        {
            EndWrite(input: null, answered, process);
        }
    }

    // The end of the run: the write of the input ends with it - the
    // token of the write is cancelled, so a writer that is still
    // writing stops - and on the failing paths the tree dies under it,
    // so a writer that hangs on a pipe the dead child will not read
    // again ends too. The run does not wait for it. The failure of a
    // write outside the caught set is observed here, the way the
    // pump's is: never left unobserved.
    //
    // The pipe of the child's input is closed here as well: a write
    // that ended abnormally - a failure outside the caught set, a
    // cancellation, a write that ends after the run - leaves the pipe
    // open, and the process's own dispose skips a stdin that was
    // accessed, so this is the one place that closes it. The close is
    // idempotent: the write's own end closes it too.
    private static void EndWrite(InputChannel? input, bool answered, Process process)
    {
        input?.Cancel();
        if (!answered)
        {
            KillTree(process);
            ClosePipeReaders(process);
        }

        _ = input?.CloseInput();
        input?.Observe();
    }

    // The run after the start: both pipes are pumped from the first
    // moment - a child that fills a pipe cannot block on it - and the one
    // wait watches the exit and both pumps under the deadline. A breach
    // (deadline, cap) kills the tree and fails the read; the caller's
    // own cancellation kills the tree too and propagates.
    //
    // The clock is the run's own, started before the write of the input
    // was invoked: the deadline covers the write too.
    private static ChildRun Collect(
        Process process,
        ChildRunOptions options,
        InputChannel? input,
        Stopwatch clock,
        CancellationToken ct)
    {
        using Pump stdout = new(options.OutputCap, options.OutputCap);
        using Pump stderr = new(options.ErrorCap, options.ErrorCeiling);
        stdout.Drain = stdout.DrainAsync(process.StandardOutput.BaseStream);
        stderr.Drain = stderr.DrainAsync(process.StandardError.BaseStream);

        Outcome outcome;
        try
        {
            outcome = AwaitOutcome(process, stdout, stderr, clock, options.Deadline, input, ct);
        }
        catch (OperationCanceledException)
        {
            KillTreeAndWait(process);
            throw;
        }

        if (outcome is not Outcome.Exited)
        {
            KillTreeAndWait(process);
            return ChildRun.Failed(BreachFailure(outcome, options, input));
        }

        return Joined(process, options, stdout, stderr, clock, input, ct);
    }

    // The answer of a run whose child is gone: the two pumps are joined
    // under the deadline's time left - a grandchild holding a pipe or a
    // tree kill that failed cannot hang the run - and a join that runs
    // out kills the tree and fails the read like the deadline itself.
    // The grandchild itself may outlive the run (m3): after the child
    // exited it is reparented, and no kill from this dead parent
    // reaches it - the read still fails closed, only the orphan lives
    // on until its pipe breaks.
    private static ChildRun Joined(
        Process process,
        ChildRunOptions options,
        Pump stdout,
        Pump stderr,
        Stopwatch clock,
        InputChannel? input,
        CancellationToken ct)
    {
        ChildFailure? joined = JoinWithin(process, stdout, options, clock, ct);
        if (joined is not null)
        {
            return ChildRun.Failed(joined);
        }

        joined = JoinWithin(process, stderr, options, clock, ct);
        if (joined is not null)
        {
            return ChildRun.Failed(joined);
        }

        ClosePipeReaders(process);
        return Answered(process, options, stdout, stderr, input, clock, ct);
    }

    private enum Outcome
    {
        Exited,
        TimedOut,
        StdoutOverCap,
        StderrOverCap,
        InputFailed,
    }

    // What ended the wait: the exit, the deadline, or a pump that saw
    // more bytes than its cap allows - a breach noticed while the child
    // still runs, so the kill does not wait for a pipe-blocked child to
    // reach the deadline first. Each round gives every open pump one
    // slice and re-reads the exit and the deadline; a pump that drained
    // within its cap drops out, and once both have, only the exit is
    // left to wait for.
    //
    // The write of the input is watched beside them (#1246 item 2), and
    // the rule is the writer's own failure against the pipe's:
    //  - a writer that failed on its own - a fault outside the pipe's
    //    set, or a cancellation that is not the run's (item 3) - left
    //    the pipe open, so the child waits for input that never comes
    //    and cannot explain anything: the run ends at once
    //    (InputFailed);
    //  - a pipe that broke under the write was closed as the end of the
    //    input, so the child sees it and says why with its own exit
    //    code and stderr: the run waits for that exit as for any other,
    //    under the run's remaining deadline and never past it, and only
    //    a child that is still running when the deadline passes leaves
    //    the failed write as the answer (DeadlineOutcome).
    private static Outcome AwaitOutcome(
        Process process,
        Pump stdout,
        Pump stderr,
        Stopwatch clock,
        TimeSpan limit,
        InputChannel? input,
        CancellationToken ct)
    {
        bool stdoutSettled = false;
        bool stderrSettled = false;
        while (!stdoutSettled || !stderrSettled)
        {
            ct.ThrowIfCancellationRequested();
            if (process.HasExited)
            {
                return Outcome.Exited;
            }

            int left = LeftMilliseconds(clock, limit);
            if (left is 0)
            {
                return DeadlineOutcome(input);
            }

            int slice = Math.Min(left, PollMilliseconds);
            Outcome? breach = RoundOf(stdout, stderr, ref stdoutSettled, ref stderrSettled, slice);
            if (breach is { } over)
            {
                return over;
            }

            if (input is { WriterFailed: true })
            {
                return Outcome.InputFailed;
            }
        }

        return AwaitExit(process, clock, limit, input, ct);
    }

    // One round over the open pumps: each for one slice, a pump that
    // breached answering the breach of its own pipe.
    private static Outcome? RoundOf(
        Pump stdout,
        Pump stderr,
        ref bool stdoutSettled,
        ref bool stderrSettled,
        int slice)
    {
        if (!stdoutSettled && SettledWithin(stdout, Outcome.StdoutOverCap, ref stdoutSettled, slice) is { } first)
        {
            return first;
        }

        return stderrSettled ? null : SettledWithin(stderr, Outcome.StderrOverCap, ref stderrSettled, slice);
    }

    // One pump for one slice: a pump that settled is answered when it
    // breached its cap and marked settled when it drained - Pending
    // leaves the flag untouched for the next round.
    private static Outcome? SettledWithin(Pump pump, Outcome breach, ref bool settled, int slice)
    {
        Pump.Settlement wait = pump.WaitSettlement(slice);
        if (wait is Pump.Settlement.OverCap)
        {
            return breach;
        }

        settled = wait is Pump.Settlement.Drained;
        return null;
    }

    // The exit alone, once both pumps are done: the same slices, the
    // same deadline - the run is not over while the child lives, even
    // with its whole output already read. The write is watched by the
    // rule of AwaitOutcome: a writer that failed on its own ends the
    // run at once, a pipe that broke leaves the child its remaining
    // deadline to exit and say why.
    private static Outcome AwaitExit(Process process, Stopwatch clock, TimeSpan limit, InputChannel? input, CancellationToken ct)
    {
        while (!process.HasExited)
        {
            ct.ThrowIfCancellationRequested();
            int left = LeftMilliseconds(clock, limit);
            if (left is 0)
            {
                return DeadlineOutcome(input);
            }

            if (input is { WriterFailed: true })
            {
                return Outcome.InputFailed;
            }

            _ = process.WaitForExit(Math.Min(left, PollMilliseconds));
        }

        return Outcome.Exited;
    }

    // What the passing of the deadline is: the failed write when the
    // write failed - the child did not explain it within the deadline,
    // so the failure of the write is the reason there is no answer -
    // and the timeout otherwise.
    private static Outcome DeadlineOutcome(InputChannel? input)
        => input is { Failed: true } ? Outcome.InputFailed : Outcome.TimedOut;

    // The bounded join of one pump after the child is gone: the
    // deadline's time left, no more - a grandchild holding a pipe or a
    // tree kill that failed cannot hang the run. A join that runs out
    // kills the tree and fails the read like the deadline itself. The
    // grandchild itself may outlive the run (m3): after the child
    // exited it is reparented, and no kill from this dead parent
    // reaches it - the read still fails closed, only the orphan lives
    // on until its pipe breaks.
    private static ChildFailure? JoinWithin(
        Process process,
        Pump pump,
        ChildRunOptions options,
        Stopwatch clock,
        CancellationToken ct)
    {
        // Slices, like AwaitExit: a caller's cancellation is seen within
        // one slice, not after the whole deadline.
        while (true)
        {
            if (ct.IsCancellationRequested)
            {
                KillTreeAndWait(process);
                ct.ThrowIfCancellationRequested();
            }

            int left = LeftMilliseconds(clock, options.Deadline);
            if (pump.Done.Wait(Math.Min(left, PollMilliseconds), CancellationToken.None))
            {
                return null;
            }

            if (left <= PollMilliseconds)
            {
                break;
            }
        }

        KillTreeAndWait(process);
        return new ChildFailure(
            ChildFailureKind.OutputDidNotClose,
            $"{options.Command}: output did not close within {LimitText(options.Deadline)}",
            Error: null);
    }

    // The deadline's time left as the waits take it: clamped to the int
    // range and away from the negative, which a wait would read as "no
    // deadline at all" - a run already past its deadline needs the
    // smallest wait there is.
    private static int LeftMilliseconds(Stopwatch clock, TimeSpan limit)
        => (int)Math.Clamp((limit - clock.Elapsed).TotalMilliseconds, 0, int.MaxValue);

    // The answer of a run that exited inside its deadline: an output
    // that ran past its cap after the exit was seen first is answered
    // on the pump's OverCap flag, before the not-Succeeded refusal -
    // a pump that stopped on its cap never sets Succeeded, so the
    // other order would answer the same breach with the generic
    // "could not be read" instead of the message that names the cap.
    // Then a pump that did not end whole - a pipe failure it caught,
    // or a fault outside the caught set, refused on the pump's
    // Succeeded flag rather than the task's racing IsFaulted - is the
    // failed read.
    //
    // A child that answered with an exit of zero is an answer only when
    // the write of its input completed (#1246 item 3): the write is
    // waited for under the run's remaining deadline (UnfinishedWrite),
    // and a write that failed or did not complete is no answer - the
    // child read an input that ended early, or never read it. A child
    // that refused with an exit of its own keeps it, whatever the
    // write did: the refusal says why the child is gone, and the
    // caller judges it.
    private static ChildRun Answered(
        Process process,
        ChildRunOptions options,
        Pump stdout,
        Pump stderr,
        InputChannel? input,
        Stopwatch clock,
        CancellationToken ct)
    {
        if (stdout.OverCap)
        {
            return ChildRun.Failed(OutputOverCapFailure(options));
        }

        if (stderr.OverCap)
        {
            return ChildRun.Failed(ErrorOverCapFailure(options));
        }

        ChildFailure? read = ReadFailure(stdout, options) ?? ReadFailure(stderr, options);
        if (read is not null)
        {
            return ChildRun.Failed(read);
        }

        if (process.ExitCode is 0 && input is not null && UnfinishedWrite(process, input, options, clock, ct) is { } write)
        {
            return ChildRun.Failed(write);
        }

        return new ChildRun(process.ExitCode, stdout.OutputMemory, stderr.OutputMemory, stderr.Truncated, Failure: null)
        {
            OutputBuffer = stdout.OutputBuffer is { } buffer ? new ChildRun.OutputBufferOwner(buffer) : null,
        };
    }

    // The write of a child that answered with an exit of zero, judged
    // once the write has ended: it is waited for under the run's
    // remaining deadline and never past it - a write still in flight
    // when the child exits may be a moment from its end. A write that
    // failed is the failed write; a write that did not complete within
    // the deadline - still in flight when it passed - is the timeout of
    // the run; a write that completed is no failure.
    private static ChildFailure? UnfinishedWrite(
        Process process,
        InputChannel input,
        ChildRunOptions options,
        Stopwatch clock,
        CancellationToken ct)
    {
        bool ended = WriteEndedWithin(process, input, options, clock, ct);
        if (input.Failed)
        {
            return InputWriteFailure(options, input);
        }

        return ended && input.Completed ? null : TimedOutFailure(options);
    }

    // The bounded wait for the end of the write, in slices like
    // JoinWithin: the run's remaining deadline and never past it, and a
    // caller's cancellation is seen within one slice - not after the
    // whole time left - and ends the run the way it ends every other
    // wait of it: the tree is killed and the cancellation propagates.
    private static bool WriteEndedWithin(
        Process process,
        InputChannel input,
        ChildRunOptions options,
        Stopwatch clock,
        CancellationToken ct)
    {
        while (true)
        {
            if (ct.IsCancellationRequested)
            {
                KillTreeAndWait(process);
                ct.ThrowIfCancellationRequested();
            }

            int left = LeftMilliseconds(clock, options.Deadline);
            if (input.WaitEnded(Math.Min(left, PollMilliseconds)))
            {
                return true;
            }

            if (left <= PollMilliseconds)
            {
                return false;
            }
        }
    }

    // A pump that did not end whole is the failed read, whatever
    // ended it: Done fires in the finally BEFORE the task becomes
    // Faulted, so the gate is the Succeeded flag the pump sets as the
    // last statement of its try - never Drain.IsFaulted, whose
    // visibility races the join. A caught pipe failure names itself
    // (Failure); a fault outside the caught set may not be visible on
    // Drain yet, so the read fails closed on the flag alone and the
    // task - when it has faulted by now - only names the cause (m1).
    private static ChildFailure? ReadFailure(Pump pump, ChildRunOptions options)
    {
        if (pump.Succeeded)
        {
            return null;
        }

        if (pump.Failure is not null)
        {
            return new ChildFailure(
                ChildFailureKind.ReadFailed,
                $"{options.Command}: could not be read: {Sanitized(pump.Failure.Message)}",
                pump.Failure);
        }

        Exception? faulted = pump.Drain.IsFaulted ? pump.Drain.Exception?.InnerException : null;
        return new ChildFailure(
            ChildFailureKind.ReadFaulted,
            $"{options.Command}: {options.ChildName}'s output could not be read",
            faulted);
    }

    // The failure of a breach seen while the child still ran: the
    // command and the reason - the deadline it overran, the cap its
    // output passed, or the write of its input that failed.
    private static ChildFailure BreachFailure(Outcome outcome, ChildRunOptions options, InputChannel? input)
    {
        return outcome switch
        {
            Outcome.TimedOut => TimedOutFailure(options),
            Outcome.StdoutOverCap => OutputOverCapFailure(options),
            Outcome.InputFailed => InputWriteFailure(options, input),
            _ => ErrorOverCapFailure(options),
        };
    }

    // The failure of a run past its deadline: the command and the
    // deadline it overran.
    private static ChildFailure TimedOutFailure(ChildRunOptions options)
    {
        return new ChildFailure(
            ChildFailureKind.TimedOut,
            $"{options.Command}: timed out after {LimitText(options.Deadline)}",
            Error: null);
    }

    // The limit of a run as a message names it: its seconds to two
    // places, as every caller's message has always shown them. A
    // positive limit under five milliseconds - the last of a caller's
    // budget handed to one run (GitCli's read of blobs) - would round to
    // "0s", a limit the run never had: it is named in whole
    // milliseconds instead, rounded up, so it is never shown as none.
    private static string LimitText(TimeSpan limit)
    {
        string seconds = limit.TotalSeconds.ToString("0.##", CultureInfo.InvariantCulture);
        if (limit <= TimeSpan.Zero || seconds is not "0")
        {
            return seconds + "s";
        }

        return Math.Ceiling(limit.TotalMilliseconds).ToString("0", CultureInfo.InvariantCulture) + "ms";
    }

    // The failure of a write of the input: the command, the name of
    // the child and what the write raised - a pipe that broke, a
    // reader disposed under the write.
    private static ChildFailure InputWriteFailure(ChildRunOptions options, InputChannel? input)
    {
        Exception? failure = input?.Failure;
        return new ChildFailure(
            ChildFailureKind.InputWriteFailed,
            failure is null
                ? $"{options.Command}: could not write {options.ChildName}'s standard input"
                : $"{options.Command}: could not write {options.ChildName}'s standard input: {Sanitized(failure.Message)}",
            failure);
    }

    // The failure of an answer past the cap of its stdout: the command
    // and the cap it passed.
    private static ChildFailure OutputOverCapFailure(ChildRunOptions options)
    {
        return new ChildFailure(
            ChildFailureKind.OutputOverCap,
            string.Create(CultureInfo.InvariantCulture, $"{options.Command}: output larger than {options.OutputCap} bytes"),
            Error: null);
    }

    // The failure of an error output past its ceiling: the command and
    // the ceiling it passed.
    private static ChildFailure ErrorOverCapFailure(ChildRunOptions options)
    {
        return new ChildFailure(
            ChildFailureKind.ErrorOverCap,
            string.Create(CultureInfo.InvariantCulture, $"{options.Command}: error output larger than {options.ErrorCeiling} bytes"),
            Error: null);
    }

    // One pipe's pump: an asynchronous drain that nobody awaits - the
    // ManualResetEventSlim Done is the join, set in `finally` so the
    // join always returns - reading in chunks and counting bytes. The
    // first chunk past the cap ends the pump with OverCap set: the
    // child may then block on the pipe it filled, which is why the
    // caller answers a breach by killing the tree. The pump catches
    // only what a pipe read raises (IOException, ObjectDisposedException,
    // InvalidOperationException, NotSupportedException,
    // OperationCanceledException - the abandonment path of a read left
    // pending on a reader disposed under it included) and records it in
    // Failure; anything else faults Drain and leaves Succeeded unset,
    // and the answering path refuses the pump on that flag - never on
    // IsFaulted, for Done fires before the task's fault is visible -
    // so a type outside the caught set can never surface as empty
    // bytes with exit 0 (m1), while Dispose observes the fault on the
    // paths that abandon the run, so nothing faults unobserved. Done
    // is an event rather than a disposed-with-pump handle on purpose:
    // an abandoned pump Sets it after the run has returned, and its
    // finalizer - not a Dispose racing that Set - reclaims the handle.
    private sealed class Pump(long cap, long ceiling) : IDisposable
    {
        internal enum Settlement
        {
            Pending,
            Drained,
            OverCap,
        }

        private readonly long _cap = cap;
        private readonly long _ceiling = ceiling;
        private long _total;
        private readonly MemoryStream _collected = new();
        private readonly byte[] _chunk = new byte[ChunkBytes];
        private volatile bool _succeeded;

        internal ManualResetEventSlim Done { get; } = new(initialState: false);

        // The drain task, held so a fault outside the caught set -
        // which faults it instead of recording Failure, leaving
        // Succeeded unset - can name the cause when the answering path
        // refuses the pump, and is observed (Dispose) on the paths
        // that abandon the run: never left unobserved. It is never the
        // gate of an answer: Done fires before the task's fault is
        // visible on it.
        internal Task Drain { get; set; } = Task.CompletedTask;

        internal bool OverCap { get; private set; }

        // Whether the pipe carried more than the pump kept: the bytes past
        // the cap were read and dropped (only a pump whose ceiling is above
        // its cap does that).
        internal bool Truncated { get; private set; }

        internal Exception? Failure { get; private set; }

        // The bytes the pump collected: the buffer of the stream it
        // wrote them into, as a memory of the length it wrote - the
        // runner's own bytes and never a copy of them. A caller that
        // wants an array of its own copies them once.
        internal ReadOnlyMemory<byte> OutputMemory { get; private set; }

        // The buffer those bytes lie in, beside the memory of them: the
        // array of the stream the bytes were written into - the pump's
        // own buffer, which can be larger than the collected bytes when
        // the buffer outgrew them. Handed to the run's answer so a
        // caller can take the bytes where they lie, as the memory of the
        // buffer and the answer's length (TakeOutput, #1246); the pump
        // is disposed by then, and the array lives on through the
        // answer. Null until the drain stored the bytes.
        internal byte[]? OutputBuffer { get; private set; }

        // Whether the drain ended whole with its bytes stored: the
        // only gate an answer trusts. Success has to be a flag the
        // pump raises itself - as the last statement of the try, a
        // volatile write that publishes the flag and the bytes written
        // before it ahead of the Done.Set() the finally performs -
        // because Done fires BEFORE the task becomes Faulted: a waiter
        // joined on Done cannot judge the read on Drain.IsFaulted,
        // whose visibility races the join and would let a faulting
        // drain answer as partial bytes with exit 0.
        internal bool Succeeded => _succeeded;

        // A drain that already faulted is observed before its buffer
        // goes: reading the task's exception is what keeps a fault on
        // an abandoned path from going unobserved.
        public void Dispose()
        {
            if (Drain.IsFaulted)
            {
                _ = Drain.Exception;
            }

            _collected.Dispose();
        }

        // The bytes the pump collected, stored for the answer: the memory
        // of them and the buffer they lie in, both from the stream the
        // bytes were written into - the runner's own bytes, never a copy
        // of them - and the buffer handed over beside them, for the
        // caller that takes the bytes as one array where they lie
        // (#1246).
        private void StoreCollected()
        {
            byte[] collected = _collected.GetBuffer();
            OutputMemory = collected.AsMemory(0, (int)_collected.Length);
            OutputBuffer = collected;
        }

        internal async Task DrainAsync(Stream stream)
        {
            try
            {
                while (true)
                {
                    int read = await stream.ReadAsync(_chunk, CancellationToken.None).ConfigureAwait(false);
                    if (read is 0)
                    {
                        break;
                    }

                    _total += read;
                    if (_total > _ceiling)
                    {
                        OverCap = true;
                        break;
                    }

                    int keep = (int)Math.Min(read, _cap - _collected.Length);
                    if (keep < read)
                    {
                        Truncated = true;
                    }

                    if (keep > 0)
                    {
                        await _collected.WriteAsync(_chunk.AsMemory(0, keep), CancellationToken.None).ConfigureAwait(false);
                    }
                }

                // The bytes of the pump are the buffer of the stream it
                // wrote them into, with the length it wrote, and the
                // buffer itself is handed over beside them (#1246).
                StoreCollected();

                // The last statement of the try on purpose: this
                // volatile write publishes the stored bytes and the
                // success flag together, ahead of the Done.Set() the
                // finally performs. Done fires before the task becomes
                // Faulted, so a waiter joined on Done judges success on
                // this flag, never on Drain.IsFaulted.
                _succeeded = true;
            }
            // The pump is a sink for what a pipe read raises, and only
            // that: the filter names the types a read on one of these
            // pipes can throw - a reader disposed under a pending read
            // included - recorded here and answered as a failed read.
            // Anything else faults Drain, which leaves Succeeded unset
            // for the answering path to refuse, and which the
            // abandoning paths observe - a rethrow is the one thing a
            // pump must not do.
            catch (Exception ex) when (ex is IOException or ObjectDisposedException
                or InvalidOperationException or NotSupportedException or OperationCanceledException)
            {
                Failure = ex;
            }
            finally
            {
                Done.Set();
            }
        }

        // One bounded join of the pump: Pending when the slice ran
        // out, Drained when the pipe ended inside the cap — ended
        // whole or failed, for a failed pump records its failure on
        // itself and leaves Succeeded unset; the consumer re-checks
        // Succeeded before it answers — and OverCap when the output
        // grew past it.
        internal Settlement WaitSettlement(int milliseconds)
        {
            if (!Done.Wait(milliseconds, CancellationToken.None))
            {
                return Settlement.Pending;
            }

            return OverCap ? Settlement.OverCap : Settlement.Drained;
        }
    }

    // The start: a child that cannot start is the failed run, not a
    // crash of the tool. Nothing that can throw comes after
    // process.Start() in here - everything later runs inside the guard
    // of RunAsync.
    private static ChildFailure? Start(Process process, ChildRunOptions options)
    {
        try
        {
            _ = process.Start();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
            or IOException or ObjectDisposedException)
        {
            return new ChildFailure(
                ChildFailureKind.StartFailed,
                $"{options.Command}: could not start {options.ChildName}: {Sanitized(ex.Message)}",
                ex);
        }

        return null;
    }

    // Stdin is closed right after the start, so a child that reads it sees
    // end-of-file, never a terminal the run could hang on. A close
    // that throws after the start still lands inside the guard of
    // RunAsync: the tree dies before the read fails (M3). A start that
    // redirects no stdin at all has no pipe to close - the child keeps
    // the host's stdin, what it had before the runner existed - and
    // the run stays bounded by its deadline either way.
    private static ChildFailure? CloseInput(Process process, ChildRunOptions options)
    {
        if (!options.StartInfo.RedirectStandardInput)
        {
            return null;
        }

        try
        {
            process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
            or IOException or ObjectDisposedException)
        {
            return new ChildFailure(
                ChildFailureKind.InputCloseFailed,
                $"{options.Command}: could not close {options.ChildName}'s standard input: {Sanitized(ex.Message)}",
                ex);
        }

        return null;
    }

    // The stdin of a run that has something to say to its child: the
    // writer runs beside the pumps, and the pipe is closed when the
    // write ends - a child that reads its input to the end sees the end
    // of it, and a child that waits for more of it is released.
    //
    // The writer runs off the caller's path: a writer whose own
    // synchronous part blocks - a write of many bytes into a pipe the
    // child never reads - would otherwise hold the run before the
    // deadline even starts. The deadline of the run covers the write,
    // and the run never waits for a writer that never returns.
    //
    // A writer that fails is a failed run: the child would wait for
    // input that never comes, so the tree is killed and the run fails
    // closed with the kind of the breach, instead of waiting for the
    // deadline to say what the write already said. A write that ends
    // with words of its own - a failure outside the caught set - is a
    // failure of the write too: the pipe is not closed as the end of
    // an input that was not written, and the child is killed under the
    // failure, so a partial answer is never the answer of the run. The
    // pipe itself is closed when the run ends, whatever ended the
    // write: the process's own dispose skips a stdin that was
    // accessed.
    //
    // The failure is kept and not thrown: the write is nobody's await,
    // and the run that watches the channel reads the failure off it.
    // The fields are volatile, so the run that polls them sees the
    // failure as soon as the write has written it.
    //
    // Two failures are told apart (#1246 items 2 and 3): the pipe's - a
    // pipe that broke under the write, after which the pipe is closed
    // and the child can explain itself with its own exit - and the
    // writer's own - a fault outside the pipe's set, or a cancellation
    // that is not the run's - after which the pipe stays open and the
    // child cannot. A cancellation is the run's when the run's own
    // token (the one handed to the writer, cancelled when the run ends,
    // at its deadline or otherwise) is cancelled; any other cancellation is
    // the writer giving up on its own, a failure of the write and never
    // a timeout of the run.
    private sealed class InputChannel : IDisposable
    {
        private readonly CancellationTokenSource _cancel;

        private readonly Task _write;

        // The pipe of the child's input, captured once: the process is
        // gone by the time a late write ends, and the process's own
        // dispose skips a stdin that was accessed - so this writer is
        // the only one that can close it.
        private readonly StreamWriter _input;

        private volatile Exception? _failure;

        // The writer's own failure: a fault outside the pipe's set, or a
        // cancellation that is not the run's.
        private volatile Exception? _writerFailure;

        private volatile bool _completed;

        // Whether the pipe is closed already: the close is idempotent,
        // because the write's own end and the run's end both close it.
        private int _closed;

        private InputChannel(StreamWriter input, GitStandardInputWriter writer)
        {
            // The token of the write is the run's own: the run cancels
            // it when it ends - at its deadline or on any other end - so
            // a writer that waits on it stops waiting. The caller's own
            // cancel reaches the write the same way - the run notices it
            // and ends. It is not cancelled on a timer of its own: the
            // deadline is the run's clock alone, so the verdict at the
            // deadline never races a writer's reaction to the token.
            _cancel = new CancellationTokenSource();
            _input = input;
            _write = WriteAsync(input.BaseStream, writer, _cancel.Token);
        }

        // The channel of the input, with the pipe of the child's stdin
        // captured once: the run closes it on every path that does not
        // hand it over as the end of an input, and the process's own
        // dispose would not.
        internal static InputChannel Start(Process process, GitStandardInputWriter writer)
            => new(process.StandardInput, writer);

        // Whether the write failed, either way: the pipe broke, or the
        // writer failed on its own.
        internal bool Failed => _failure is not null || WriterFailed;

        // Whether the writer failed on its own: the pipe stays open, the
        // child waits for input that never comes and cannot explain it,
        // so the run ends at once. The failure is recorded before the
        // write ends, so the run never judges it on the task's racing
        // IsFaulted alone.
        internal bool WriterFailed => _writerFailure is not null || _write.IsFaulted;

        // Whether the writer returned with all its words written and
        // the pipe closed as the end of the input.
        internal bool Completed => _completed && _failure is null;

        // What the write raised, when it failed: the pipe's failure, or
        // the writer's own - recorded, or the fault of the task.
        internal Exception? Failure => _failure ?? _writerFailure ?? Fault;

        // The end of the write, whatever ended it: set after the pipe
        // was closed or left open, so a run that saw it set reads the
        // write's verdict whole. An event and not a disposed-with-the-
        // channel handle, like the pump's Done: a write that ends after
        // the run Sets it, and its finalizer reclaims the handle.
        private ManualResetEventSlim Ended { get; } = new(initialState: false);

        // One bounded wait for the end of the write: true when the write
        // ended within the milliseconds given.
        internal bool WaitEnded(int milliseconds) => Ended.Wait(milliseconds, CancellationToken.None);

        // The fault of a write that did not complete: the exception the
        // writer raised, seen on the task that carries it.
        private Exception? Fault => _write.IsFaulted ? _write.Exception?.InnerException : null;

        // The end of the write that never came: the token of the write
        // is cancelled, and the tree dies under it.
        internal void Cancel()
        {
            try
            {
                _cancel.Cancel();
            }
            catch (AggregateException)
            {
                // A callback of the cancellation that throws is never a
                // second failure.
            }
        }

        // The failure of a write outside the caught set is observed
        // here, the way the pump's is: never left unobserved. The
        // continuation stays on the task, so a write that fails after
        // the run ended is observed too.
        internal void Observe()
        {
            _ = _write.ContinueWith(
                static faulted => _ = faulted.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        // The end of the channel: the token of the write goes with it,
        // and the pipe of the child's input with it - a pipe that stays
        // open is a descriptor nobody reclaims. A write that is still
        // running sees the token disposed - and fails on it, the way
        // it fails on a closed pipe.
        public void Dispose()
        {
            _cancel.Dispose();
            _ = CloseInput();

            try
            {
                _input.Dispose();
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
                or IOException or ObjectDisposedException)
            {
                // A close that fails is never a second failure.
            }
        }

        // The write of the child's input: the caller's writer writes
        // into the pipe, and the pipe is closed when the write ends. A
        // failure of the write is recorded, not thrown: the run is
        // failed by the caller that watches this channel.
        //
        // The writer is invoked off this thread (Task.Run), so its own
        // synchronous part - a write that blocks on a pipe the child
        // never reads - cannot hold the run before its deadline
        // starts. The write is never waited for past the run: a writer
        // that never returns is observed, not awaited.
        private async Task WriteAsync(Stream pipe, GitStandardInputWriter writer, CancellationToken ct)
        {
            try
            {
                await Task.Run(
                    async () => await writer(pipe, ct).ConfigureAwait(false),
                    ct).ConfigureAwait(false);
                _completed = true;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // A pipe that broke under the write: the child's own
                // refusal may follow, so the pipe is closed as the end
                // of an input that ended early.
                _failure = ex;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // The run's own token: its deadline passed or the run
                // ended, and the run answers that - not the write.
            }
            catch (OperationCanceledException ex)
            {
                // A cancellation that is not the run's: the writer gave
                // up on its own, a failure of the write (#1246 item 3).
                _writerFailure = ex;
            }
            catch (Exception ex)
            {
                // Any other failure of the writer is recorded before the
                // write ends and rethrown, so the task faults as it did
                // and the run reads the failure off the field at once.
                _writerFailure = ex;
                throw;
            }
            finally
            {
                CloseOrLeave();
                Ended.Set();
            }
        }

        // The pipe of the child's input: closed when the write ends, so
        // a child that reads its input to the end sees the end of it. A
        // write that did not end - a failure outside the caught set -
        // leaves the pipe open: the end of an input that was not
        // written is not the end of the input, so the child waits for
        // words that never come, and the run kills it. The run's end
        // closes the pipe anyway (EndWrite), so no path leaves it
        // open.
        private void CloseOrLeave()
        {
            if (!_completed && _failure is null)
            {
                return;
            }

            RecordCloseFailure(CloseInput());
        }

        // The close of the pipe of the child's input: the captured
        // writer, closed once - a pipe that is closed already is not a
        // failure. Disposing the writer releases the pipe under it: a
        // stdin that was accessed is not closed by the process's own
        // dispose, and a pipe that stays open is a descriptor nobody
        // reclaims.
        internal Exception? CloseInput()
        {
            if (Interlocked.Exchange(ref _closed, 1) is not 0)
            {
                return null;
            }

            try
            {
                _input.Dispose();
                return null;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
                or IOException or ObjectDisposedException)
            {
                return ex;
            }
        }

        // The failure of the close of the pipe: the write's own failure
        // is the one that says why the input ended, and it stays.
        private void RecordCloseFailure(Exception? closed)
        {
            if (closed is null || _failure is not null)
            {
                return;
            }

            _failure = closed;
        }
    }

    // The kill of a run that breached - the tree, not the process
    // alone: a child may have a child of its own holding the pipes -
    // and a kill that fails is never a second failure on top of the
    // breach (m2): not the AggregateException of a Unix tree kill that
    // could not reach one member, not a NotSupportedException of a
    // platform without the tree kill. One limit stays (m3): a
    // grandchild that outlives the child is already reparented, and no
    // kill from this dead parent reaches it - the read still fails
    // closed, only the orphan lives on.
    internal static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception
            or AggregateException or NotSupportedException)
        {
        }
    }

    private static void KillTreeAndWait(Process process)
    {
        KillTree(process);
        try
        {
            _ = process.WaitForExit(KillWaitMilliseconds);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // A wait that cannot be made is never a second failure.
        }
    }

    // The pipe readers of the run, closed by the run itself: once the
    // pumps took BaseStream, Process.Dispose no longer closes them
    // (m4), and a descriptor must not wait for a finalizer - a deps
    // scan that reads many blobs would accumulate one pipe per read.
    // The answering path closes them in Collect after the joins; every
    // failing path closes them here after the kill. A pump still
    // pending on the pipe records the disposal as its Failure and sets
    // Done.
    private static void ClosePipeReaders(Process process)
    {
        CloseReader(process.StandardOutput);
        CloseReader(process.StandardError);
    }

    private static void CloseReader(StreamReader reader)
    {
        try
        {
            reader.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception
            or IOException or ObjectDisposedException)
        {
            // A close failure is never a second failure.
        }
    }

    // The one sanitiser every untrusted text - a path the child
    // printed, a record that did not parse, the child's own stderr -
    // passes through on its way into a failure message (m7): a control
    // character (C0, so CR, LF and TAB, DEL and the C1 range), the line
    // and paragraph separators U+2028 and U+2029, and the bidi
    // controls (U+200E, U+200F, U+202A-U+202E, U+2066-U+2069) become
    // '?', so a repository cannot forge lines, terminal escapes or bidi
    // tricks in the gate's output, and no message carries more than 300
    // characters of it. The bound mask of the runner (BoundedGit.
    // SanitizedMask, m3 of the review over #1300 + #1305) sees the text
    // BEFORE the cap: a tool whose quoted text can hold its own secrets
    // masks the whole of it, and the cut cannot split a match in half.
    internal static string Sanitized(string text)
    {
        string masked = BoundedGit.SanitizedMask is { } mask ? mask(text) : text;
        string capped = masked.Length > MessageCapCharacters ? masked[..MessageCapCharacters] : masked;
        if (!capped.Any(static c => RefusesMessage(c)))
        {
            return capped;
        }

        char[] chars = capped.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (RefusesMessage(chars[i]))
            {
                chars[i] = '?';
            }
        }

        return new string(chars);
    }

    // Whether the character never reaches a failure message as itself:
    // the control ranges, the line and paragraph separators, and the
    // bidi controls, which IsControl does not cover (they are Cf, not
    // Cc).
    private static bool RefusesMessage(char c)
    {
        return char.IsControl(c)
            || c is '\u2028' or '\u2029' or '\u200E' or '\u200F'
                or (>= '\u202A' and <= '\u202E')
                or (>= '\u2066' and <= '\u2069');
    }
}
