using System.ComponentModel;
using System.Diagnostics;

namespace Sy11a.Gate;

// The one start of a child whose program may have been written a moment ago (the fake dotnet of a test, a tool that was just
// installed). ETXTBSY (errno 26): exec of an executable fails while any process still holds a write handle to it, and a
// child that another thread forked in that moment holds one until its own exec (the fork-inherited write fd; Go's os/exec
// retries the same way). The handle goes away within milliseconds, so the start is retried a bounded number of times with a
// growing delay (10, 20, 40 and 80 ms). Any other error, and the last ETXTBSY, is thrown as it is, so each caller keeps its own
// could-not-start mapping. Every attempt gets a fresh Process (a Process whose Start threw is not reusable); a failed one is
// disposed before the delay. The caller owns, and disposes, the Process that is returned.
//
// Public (#1222), so the start sites of the tools that get no InternalsVisibleTo grant of the gate (the catalog, the test
// tool) take the same retry. StartAsync is public with its start and clock seams as part of the contract: every caller
// spells the start it wants (the production one is ProcessStartRetry.SystemStart) and the clock it waits on (the
// production one is TimeProvider.System), so the retry cannot drift apart from the site that uses it. The Process
// factory is not a seam: every attempt is a fresh Process with the caller's start info. An internal synchronous twin
// serves the synchronous start site (the deps gate's platform listing); its pause between the attempts is a real sleep
// of at most 150 ms in total.
public static class ProcessStartRetry
{
    // errno 26 on Linux and macOS; on Windows 26 is ERROR_NOT_DOS_DISK, an unrelated failure that must not be retried.
    private const int TextFileBusyErrno = 26;

    // The bound and the delays are shared with the sandboxed build (BuildProcess.RunSandboxedAsync), whose ETXTBSY comes
    // back as bwrap's exit, not as a start that threw: one bound and one schedule for every busy-file retry.
    internal const int MaxStartAttempts = 5;

    private const int StartRetryBaseMilliseconds = 10;

    // The production start: the child's own Process.Start(). Every production caller passes this one delegate, so the
    // production path and the rows' seam cannot drift apart; a caller that starts a child some other way (the rows) passes
    // its own start instead.
    public static readonly Func<Process, bool> SystemStart = static process => process.Start();

    // The pause after the failed attempt `failedAttempt` (1-based): 10, 20, 40 and 80 ms.
    internal static TimeSpan RetryDelay(int failedAttempt)
        => TimeSpan.FromMilliseconds(StartRetryBaseMilliseconds << (failedAttempt - 1));

    // Returns null when `start` answered false (the process could not be started, no retry). The start and the delay
    // between attempts are the seams of the rows; the Process factory is not a seam - every attempt is a fresh Process
    // with the given start info.
    public static async Task<Process?> StartAsync(
        ProcessStartInfo startInfo,
        Func<Process, bool> start,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(timeProvider);

        for (int attempt = 1; ; attempt++)
        {
            if (TryAttempt(startInfo, static info => new Process { StartInfo = info }, start, attempt, out Process? started))
            {
                return started;
            }

            await Task.Delay(RetryDelay(attempt), timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    // The synchronous twin of StartAsync, for a start site that waits synchronously anyway (the deps gate's platform listing).
    // `pause` is the wait between two attempts: the real sleep in production, the seam of the rows.
    internal static Process? Start(ProcessStartInfo startInfo, Func<Process, bool> start, Action<TimeSpan> pause)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(pause);

        for (int attempt = 1; ; attempt++)
        {
            if (TryAttempt(startInfo, static info => new Process { StartInfo = info }, start, attempt, out Process? started))
            {
                return started;
            }

            pause(RetryDelay(attempt));
        }
    }

    // One attempt, shared by both loops: true when it is the answer - the started Process, or null when `start` answered false
    // (could not start, no retry) - and false after a retryable ETXTBSY that leaves attempts, with the failed Process disposed.
    // Any other error, and the last ETXTBSY, is thrown as it is.
    private static bool TryAttempt(
        ProcessStartInfo startInfo,
        Func<ProcessStartInfo, Process> create,
        Func<Process, bool> start,
        int attempt,
        out Process? started)
    {
        started = null;
        Process? process = create(startInfo);
        try
        {
            if (start(process))
            {
                started = process;
                process = null;
            }

            return true;
        }
        catch (Win32Exception ex) when (IsRetryable(ex) && attempt < MaxStartAttempts)
        {
            return false;
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static bool IsRetryable(Win32Exception exception)
        => !OperatingSystem.IsWindows() && exception.NativeErrorCode == TextFileBusyErrno;
}
