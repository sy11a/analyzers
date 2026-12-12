using System.ComponentModel;
using System.Diagnostics;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The shared start of a child whose program may have been written a moment ago: ETXTBSY (errno 26) is retried at most five
/// times with the delays 10, 20, 40 and 80 ms, a fresh Process per attempt, every failed one disposed. Nothing here starts a
/// real process but one (the row that proves the returned process is not disposed starts it): the start is a delegate and the
/// clock is a hand-written one. The helper builds its own Process per attempt, so a disposal shows as the refusal of a later start
/// (<see cref="ObjectDisposedException"/>: Process.Dispose does not raise Component.Disposed).
/// </summary>
public sealed class ProcessStartRetryTests
{
    private const int TextFileBusy = 26;

    private const int NoSuchFile = 2;

    private static readonly ProcessStartInfo _startInfo = new("/bin/true") { UseShellExecute = false };

    // A start that records the Process it is handed, then answers `answer`.
    private static Func<Process, bool> Recording(List<Process> seen, bool answer)
    {
        return process =>
        {
            seen.Add(process);
            return answer;
        };
    }

    // A Process the helper disposed refuses a start; one it did not dispose would start (the row that wants that says so).
    private static void AssertDisposed(Process process)
        => _ = Assert.Throws<ObjectDisposedException>(() => process.Start());

    // A start that counts the call and fails with the errno.
    private static Func<Process, bool> Throwing(int errno, Action count)
    {
        return _ =>
        {
            count();
            throw new Win32Exception(errno);
        };
    }

    // Fires the pending timers until the task is done; bounded, so a retry that never completes fails the row.
    private static async Task<T> CompleteAsync<T>(Func<Task<T>> begin, ManualTimeProvider clock)
    {
        Task<T> task = begin();
        for (int pass = 0; pass < 5_000 && !task.IsCompleted; pass++)
        {
            clock.FireAll();
            await Task.Delay(TimeSpan.FromMilliseconds(1), TimeProvider.System, TestContext.Current.CancellationToken);
        }

        Assert.True(task.IsCompleted, "the start never completed");
        return await task;
    }

    private static async Task WaitForTimersAsync(ManualTimeProvider clock, int count)
    {
        for (int pass = 0; pass < 5_000 && clock.DueTimes.Count < count; pass++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1), TimeProvider.System, TestContext.Current.CancellationToken);
        }

        Assert.True(clock.DueTimes.Count >= count, "the delay timer was never created");
    }

    [Fact]
    public async Task FourBusyStarts_AreRetriedWithTheDoublingDelaysAndTheFifthSucceedsAsync()
    {
        ManualTimeProvider clock = new();
        int starts = 0;

        Process? process = await CompleteAsync(
            async () => await ProcessStartRetry.StartAsync(_startInfo, _ => ++starts <= 4 ? throw new Win32Exception(TextFileBusy) : true, clock, TestContext.Current.CancellationToken),
            clock);

        using (process)
        {
            Assert.NotNull(process);
        }

        Assert.Equal(5, starts);
        Assert.Equal(
            [TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(40), TimeSpan.FromMilliseconds(80)],
            clock.DueTimes);
    }

    [Fact]
    public async Task TheFifthBusyStart_IsThrownAsItIsAfterTheFourDelaysAsync()
    {
        ManualTimeProvider clock = new();
        int starts = 0;

        Win32Exception ex = await Assert.ThrowsAsync<Win32Exception>(async () =>
            await CompleteAsync(async () => await ProcessStartRetry.StartAsync(_startInfo, Throwing(TextFileBusy, () => starts++), clock, TestContext.Current.CancellationToken), clock));

        Assert.Equal(TextFileBusy, ex.NativeErrorCode);
        Assert.Equal(5, starts);
        Assert.Equal(4, clock.DueTimes.Count);
    }

    [Fact]
    public async Task AnotherErrno_IsThrownAtOnceWithoutADelayAsync()
    {
        ManualTimeProvider clock = new();
        int starts = 0;

        Win32Exception ex = await Assert.ThrowsAsync<Win32Exception>(async () =>
            await ProcessStartRetry.StartAsync(_startInfo, Throwing(NoSuchFile, () => starts++), clock, TestContext.Current.CancellationToken));

        Assert.Equal(NoSuchFile, ex.NativeErrorCode);
        Assert.Equal(1, starts);
        Assert.Empty(clock.DueTimes);
    }

    [Fact]
    public async Task AStartThatAnswersFalse_IsNullWithoutARetryAndTheProcessIsDisposedAsync()
    {
        ManualTimeProvider clock = new();
        List<Process> seen = [];

        Process? process = await ProcessStartRetry.StartAsync(_startInfo, Recording(seen, answer: false), clock, TestContext.Current.CancellationToken);

        Assert.Null(process);
        AssertDisposed(Assert.Single(seen));
        Assert.Empty(clock.DueTimes);
    }

    [Fact]
    public async Task EveryAttemptGetsAFreshProcess_AndEachFailedOneIsDisposedAsync()
    {
        ManualTimeProvider clock = new();
        List<Process> seen = [];

        Process? process = await CompleteAsync(
            async () => await ProcessStartRetry.StartAsync(
                _startInfo,
                p =>
                {
                    // A reused Process would already be in the list and already touched.
                    Assert.DoesNotContain(p, seen);
                    Assert.False(p.EnableRaisingEvents);
                    seen.Add(p);
                    p.EnableRaisingEvents = true;
                    return seen.Count <= 2 ? throw new Win32Exception(TextFileBusy) : true;
                },
                clock,
                TestContext.Current.CancellationToken),
            clock);

        using (process)
        {
            Assert.Same(seen[2], process);
            Assert.All(seen, p => Assert.Same(_startInfo, p.StartInfo));
        }

        Assert.Equal(3, seen.Count);
        foreach (Process attempt in seen)
        {
            AssertDisposed(attempt);
        }
    }

    [Fact]
    public async Task TheStartedProcess_IsNotDisposedByTheHelperAsync()
    {
        ManualTimeProvider clock = new();
        List<Process> seen = [];

        Process? process = await ProcessStartRetry.StartAsync(_startInfo, Recording(seen, answer: true), clock, TestContext.Current.CancellationToken);

        using (process)
        {
            Process only = Assert.Single(seen);
            Assert.Same(only, process);
            // A process the helper had disposed would refuse the start (and throw ObjectDisposedException here).
            Assert.True(only.Start(), "the helper disposed the process it returned");
        }
    }

    [Fact]
    public async Task ACancellationDuringADelay_StopsTheRetriesAndDisposesTheFailedProcessAsync()
    {
        ManualTimeProvider clock = new();
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        List<Process> seen = [];

        Task<Process?> task = ProcessStartRetry.StartAsync(
            _startInfo,
            process =>
            {
                seen.Add(process);
                throw new Win32Exception(TextFileBusy);
            },
            clock,
            cancellation.Token);
        await WaitForTimersAsync(clock, 1);
        await cancellation.CancelAsync();

        bool canceled = false;
        try
        {
            _ = await task;
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }

        Assert.True(canceled);
        AssertDisposed(Assert.Single(seen));
        _ = Assert.Single(clock.DueTimes);
    }

    [Fact]
    public async Task OnWindows_Errno26IsNotRetriedBecauseItIsAnotherErrorThereAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "errno 26 is ETXTBSY only off Windows (ERROR_NOT_DOS_DISK there)");
        ManualTimeProvider clock = new();
        int starts = 0;

        _ = await Assert.ThrowsAsync<Win32Exception>(async () =>
            await ProcessStartRetry.StartAsync(_startInfo, Throwing(TextFileBusy, () => starts++), clock, TestContext.Current.CancellationToken));

        Assert.Equal(1, starts);
    }
}
