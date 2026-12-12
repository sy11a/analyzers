using System.Diagnostics;

namespace Sy11a.Gate;

// Linux fires bwrap's `--die-with-parent` (prctl(PR_SET_PDEATHSIG, SIGKILL))
// when the thread that forked the child exits, not when the process does. Both
// the gate's build runner and the test tool's sandboxed run fork after awaits,
// i.e. on a thread-pool thread, so once the pool retires that idle worker the
// kernel SIGKILLs the whole sandbox ("exited 137"). Starting the process from
// the dedicated thread created here, parked until the caller disposes the
// lease, keeps the forking thread alive for the child's whole life - which is
// why the sandbox launcher must not start from the pool.
public static class DedicatedThreadProcessStarter
{
    // Starts the process on a dedicated thread and hands the caller its
    // lease, or null when the start returned no process. The start itself
    // happens on that thread; this method waits for its outcome, so a start
    // that throws comes back as the original exception (with its original
    // stack) and a start that returned no process comes back as null.
    //
    // The completion source is a local of this method: it is handed to the
    // dedicated thread and awaited here, and no member of the lease hands
    // out a task (a task a member hands out is a foreign task), so the lease
    // carries the parking state only.
    public static async Task<ProcessStartLease?> StartAsync(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        ProcessStartLease lease = new();

        // The completion happens on the dedicated PDEATHSIG thread, so the
        // continuations must not run there: an inlined continuation would
        // keep that thread from parking for the whole rest of the run.
        // RunContinuationsAsynchronously queues them on the pool instead,
        // and the dedicated thread goes straight to its park.
        TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            StartDedicatedThread(process, lease, completion);
        }
        catch
        {
            // Nothing parks after a start that threw; releasing here only
            // covers that the caller never sees the lease.
            lease.Dispose();
            throw;
        }

        bool started;
        try
        {
            started = await completion.Task.ConfigureAwait(false);
        }
        catch
        {
            // The failure rides the completion back here and is rethrown
            // with its original stack; the lease never reaches the caller,
            // so it is released here.
            lease.Dispose();
            throw;
        }

        if (!started)
        {
            // A start that returned no process parks nothing: the dedicated
            // thread ends at once, and the caller gets no lease.
            lease.Dispose();
            return null;
        }

        return lease;
    }

    // The dedicated thread itself: the PDEATHSIG forking thread, which runs
    // the start and then parks until the caller disposes the lease. A thread
    // that cannot be started throws here, and the caller releases the lease.
    private static void StartDedicatedThread(
        Process process,
        ProcessStartLease lease,
        TaskCompletionSource<bool> completion)
    {
        Thread thread = new(() => StartOnDedicatedThread(process, lease, completion))
        {
            IsBackground = true,
            Name = "sy11a process starter (PR_SET_PDEATHSIG)",
        };
        thread.Start();
    }

    // The start on the dedicated thread: it reports the outcome through the
    // completion source (true when the process started, false when the start
    // returned no process, the original exception when the start threw) and
    // then parks until the caller disposes the lease. The outcome is
    // published only after Process.Start has fully returned or unwound, so
    // the awaiting caller never disposes the Process while Process.Start's
    // own finally blocks are still running.
    private static void StartOnDedicatedThread(
        Process process,
        ProcessStartLease lease,
        TaskCompletionSource<bool> completion)
    {
        bool started = false;
        Exception? failure = null;
        try
        {
            started = process.Start();
        }
        catch (Exception ex) when (KeepStartFailure(ex, out failure))
        {
            // The failure is kept here and published only after the start
            // has fully unwound; letting it escape here would tear the
            // whole process down with it. The filter keeps it and swallows
            // it here: a general catch that keeps the failure is CA1031's
            // target, and this thread must not die with it.
        }

        if (failure is not null)
        {
            _ = completion.TrySetException(failure);
            return;
        }

        _ = completion.TrySetResult(started);

        // A start that returned false parks nothing, so that thread ends at
        // once; every other start parks until the caller disposes the lease.
        if (!started)
        {
            return;
        }

        lease.ParkUntilReleased();
    }

    // Keeps a start failure for the publication that follows the start's
    // full unwinding: the filter of the catch above returns true, so the
    // dedicated thread does not tear the whole process down with it. It
    // touches nothing but the failure itself.
    private static bool KeepStartFailure(Exception exception, out Exception? failure)
    {
        failure = exception;
        return true;
    }

    // Holds the dedicated forking thread alive for as long as the caller uses
    // the process: Dispose releases the parked thread, which then ends, so
    // PDEATHSIG can fire only once the caller is done with the process. The
    // parked thread never touches the Process after Start(), so the caller
    // may dispose the Process and the lease in any order.
    public sealed class ProcessStartLease : IDisposable
    {
        private readonly object _gate = new();
        private bool _released;

        public void Dispose()
        {
            lock (_gate)
            {
                _released = true;
                Monitor.PulseAll(_gate);
            }
        }

        // Parks the dedicated thread (the PDEATHSIG forking thread) until
        // Dispose releases it; a lease that was disposed before the thread
        // reached this point parks not at all, so that thread ends at once.
        internal void ParkUntilReleased()
        {
            lock (_gate)
            {
                while (!_released)
                {
                    _ = Monitor.Wait(_gate);
                }
            }
        }
    }
}
