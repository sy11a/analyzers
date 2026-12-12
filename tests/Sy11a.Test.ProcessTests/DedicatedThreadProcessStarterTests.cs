using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using Sy11a.Gate;

namespace Sy11a.Test.ProcessTests;

// `DedicatedThreadProcessStarter`: bwrap's `--die-with-parent` is prctl(PR_SET_PDEATHSIG, SIGKILL), which Linux
// fires when the *thread* that forked the child exits, not the process. A start on a thread-pool thread therefore
// kills the sandbox once the pool retires that thread ("Stryker exited 137"). These tests run a real bwrap
// (`sleep` inside) so the kernel behaviour itself is under test. One class: xunit runs its tests one at a time,
// which the thread-pool tests need (a parallel burst elsewhere would change which threads the pool retires).
[SupportedOSPlatform("linux")]
public sealed class DedicatedThreadProcessStarterTests
{
    private const int SigkillExitCode = 137;
    private static readonly TimeSpan _exitTimeout = TimeSpan.FromSeconds(60);

    private static Process BwrapSleep(int seconds)
    {
        ProcessStartInfo startInfo = new("bwrap")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in new[] { "--unshare-user", "--unshare-net", "--die-with-parent", "--ro-bind", "/", "/", "--dev", "/dev", "--proc", "/proc", "sleep", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) })
        {
            startInfo.ArgumentList.Add(argument);
        }

        return new Process { StartInfo = startInfo };
    }

    private static void RunOnThreadAndWaitForItToEnd(Action action)
    {
        Thread thread = new(() => action()) { IsBackground = true };
        thread.Start();
        thread.Join();
    }

    // The calling thread only asks for the start and ends at once; the fork happens on the starter's own dedicated thread.
    private static async Task<DedicatedThreadProcessStarter.ProcessStartLease> StartFromAThreadThatThenEndsAsync(Process process)
    {
        Task<DedicatedThreadProcessStarter.ProcessStartLease?> start = Task.FromResult<DedicatedThreadProcessStarter.ProcessStartLease?>(null);
        RunOnThreadAndWaitForItToEnd(() => start = DedicatedThreadProcessStarter.StartAsync(process));
        DedicatedThreadProcessStarter.ProcessStartLease? lease = await start;
        Assert.NotNull(lease);
        return lease;
    }

    private static async Task<int> WaitForExitCodeAsync(Process process, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_exitTimeout);
        await process.WaitForExitAsync(timeout.Token);
        return process.ExitCode;
    }

    // Holds the pool's workers busy so that it grows, then lets them go idle; the pool retires idle workers after
    // about 20 s. The start runs on one of the blocked workers, as the runners did after an await.
    private static async Task<int> RunBurstThenWaitForExitAsync(Process process, CancellationToken cancellationToken)
    {
        using ManualResetEventSlim release = new(initialState: false);
        using ManualResetEventSlim started = new(initialState: false);
        IDisposable? lease = null;
        try
        {
            List<Task> burst = [];
            for (int index = 0; index < 40; index++)
            {
                bool startsTheProcess = index is 20;
                burst.Add(Task.Run(
                    async () =>
                    {
                        if (startsTheProcess)
                        {
                            lease = await DedicatedThreadProcessStarter.StartAsync(process);
                            started.Set();
                        }

                        release.Wait(cancellationToken);
                    },
                    cancellationToken));
            }

            _ = started.Wait(TimeSpan.FromSeconds(30), cancellationToken);
            await Task.Delay(TimeSpan.FromSeconds(2), TimeProvider.System, cancellationToken);
            release.Set();
            await Task.WhenAll(burst);
            return await WaitForExitCodeAsync(process, cancellationToken);
        }
        finally
        {
            lease?.Dispose();
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    [Fact]
    public async Task Start_DirectlyOnAThreadThatThenEnds_BwrapDieWithParentKillsTheChildBecausePdeathsigFollowsTheThreadAsync()
    {
        using Process process = BwrapSleep(30);

        // The thread lives a moment after the fork: bwrap arms PDEATHSIG only after it has exec'd, and a parent
        // thread that is already gone by then is never reported.
        RunOnThreadAndWaitForItToEnd(() =>
        {
            Assert.True(process.Start());
            Thread.Sleep(TimeSpan.FromSeconds(1));
        });
        int exitCode = await WaitForExitCodeAsync(process, TestContext.Current.CancellationToken);

        Assert.Equal(SigkillExitCode, exitCode);
    }

    [Fact]
    public async Task Start_FromAThreadThatThenEnds_KeepsTheBwrapChildAliveBecauseTheDedicatedThreadIsTheForkerAsync()
    {
        using Process process = BwrapSleep(4);
        DedicatedThreadProcessStarter.ProcessStartLease? lease = null;
        try
        {
            lease = await StartFromAThreadThatThenEndsAsync(process);
            await Task.Delay(TimeSpan.FromSeconds(2), TimeProvider.System, TestContext.Current.CancellationToken);

            Assert.False(process.HasExited, "the calling thread has ended; only the dedicated forking thread matters");
            Assert.Equal(0, await WaitForExitCodeAsync(process, TestContext.Current.CancellationToken));
        }
        finally
        {
            lease?.Dispose();
        }
    }

    [Fact]
    public async Task Start_FromAThreadPoolThreadWhilePoolWorkersRetire_KeepsTheBwrapChildAliveAndExitingZeroAsync()
    {
        using Process process = BwrapSleep(34);

        int exitCode = await RunBurstThenWaitForExitAsync(process, TestContext.Current.CancellationToken);

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task StartAsync_ForAMissingExecutable_RethrowsTheOriginalWin32ExceptionAsync()
    {
        using Process process = new() { StartInfo = new ProcessStartInfo("/nonexistent/sy11a-no-such-executable") { UseShellExecute = false } };

        _ = await Assert.ThrowsAsync<Win32Exception>(async () => await DedicatedThreadProcessStarter.StartAsync(process));
    }

    [Fact]
    public async Task Start_ForARunnableExecutable_ReportsStartedAndThrowsNothingAsync()
    {
        using Process process = new() { StartInfo = new ProcessStartInfo("true") { UseShellExecute = false } };
        using DedicatedThreadProcessStarter.ProcessStartLease? lease = await DedicatedThreadProcessStarter.StartAsync(process);

        await process.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(lease);
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public async Task Dispose_ReleasesTheDedicatedThreadSoItsEndFiresPdeathsigOnTheChildAsync()
    {
        using Process process = BwrapSleep(60);
        DedicatedThreadProcessStarter.ProcessStartLease? lease = await DedicatedThreadProcessStarter.StartAsync(process);
        Assert.NotNull(lease);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1), TimeProvider.System, TestContext.Current.CancellationToken);
            Assert.False(process.HasExited, "the lease is still held, so the forking thread is alive");
        }
        finally
        {
            lease.Dispose();
        }

        Assert.Equal(SigkillExitCode, await WaitForExitCodeAsync(process, TestContext.Current.CancellationToken));
    }
}
