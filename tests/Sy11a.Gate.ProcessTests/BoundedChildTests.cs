using System.Runtime.Versioning;
using System.Text;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// <see cref="BoundedChild.RunAsync"/> (#1219 item 3): the bounded runner of a child that is not a git. The children are
/// real <c>/bin/sh</c> scripts started by their full path, with no PATH or current directory touched: the exit code and the
/// bytes of both streams, an answer past a cap refused and not cut, the deadline that kills the tree, the cancellation that
/// throws, and the arguments that are refused. Unix only: the children are shell scripts.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class BoundedChildTests : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("sy11a-boundedchild-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => PlantedGit.RemoveQuietly(_base);

    private System.Diagnostics.ProcessStartInfo Script(string body)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the child is a shell script");
        return ChildProcessStartInfo.Create("/bin/sh", ["-c", body], _base);
    }

    private static async Task AssertGoneAsync(string pidFile)
    {
        string pid = (await File.ReadAllTextAsync(pidFile, Token)).Trim();
        for (int attempt = 0; attempt < 200 && Directory.Exists("/proc/" + pid); attempt++)
        {
            await Task.Delay(50, Token);
        }

        Assert.False(Directory.Exists("/proc/" + pid), "the child outlived the run");
    }

    private static async Task WaitForPidAsync(string pidFile)
    {
        for (int attempt = 0; attempt < 200 && (!File.Exists(pidFile) || new FileInfo(pidFile).Length is 0); attempt++)
        {
            await Task.Delay(50, Token);
        }

        Assert.True(File.Exists(pidFile) && new FileInfo(pidFile).Length > 0, "the child never started");
    }

    [Fact]
    public async Task RunAsync_ANonZeroExit_IsReturnedWithBothStreamsAsFailureFreeBytesAsync()
    {
        BoundedChild.Run run = await BoundedChild.RunAsync(
            Script("echo out; echo err >&2; exit 3"), cap: 1000, stderrCap: 1000, TimeSpan.FromSeconds(30), Token);

        Assert.Null(run.Failure);
        Assert.Equal(3, run.ExitCode);
        Assert.Equal("out\n", Encoding.UTF8.GetString(run.OutputBytes()));
        Assert.Equal("err\n", Encoding.UTF8.GetString(run.ErrorBytes()));
    }

    [Fact]
    public async Task RunAsync_AnOutputExactlyAtTheCap_IsKeptWholeAsync()
    {
        BoundedChild.Run run = await BoundedChild.RunAsync(
            Script("head -c 1000 /dev/zero | tr '\\0' x"), cap: 1000, stderrCap: 1000, deadline: null, Token);

        Assert.Null(run.Failure);
        Assert.Equal(0, run.ExitCode);
        Assert.Equal(1000, run.OutputBytes().Length);
    }

    [Fact]
    public async Task RunAsync_AnOutputOverTheCap_IsRefusedAndNotTruncatedAsync()
    {
        BoundedChild.Run run = await BoundedChild.RunAsync(
            Script("head -c 5000 /dev/zero | tr '\\0' x"), cap: 1000, stderrCap: 1000, deadline: null, Token);

        BoundedChild.Failure failure = Assert.IsType<BoundedChild.Failure>(run.Failure);
        Assert.Equal(BoundedChild.FailureKind.OutputOverCap, failure.Kind);
        Assert.NotEqual(1000, run.OutputBytes().Length);
    }

    [Fact]
    public async Task RunAsync_AnErrorOutputOverItsCap_IsRefusedEvenWithAZeroExitAsync()
    {
        BoundedChild.Run run = await BoundedChild.RunAsync(
            Script("echo out; head -c 5000 /dev/zero | tr '\\0' e >&2"), cap: 1000, stderrCap: 1000, deadline: null, Token);

        BoundedChild.Failure failure = Assert.IsType<BoundedChild.Failure>(run.Failure);
        Assert.Equal(BoundedChild.FailureKind.ErrorOverCap, failure.Kind);
    }

    [Fact]
    public async Task RunAsync_AFileNameThatDoesNotStart_IsAStartFailureAsync()
    {
        System.Diagnostics.ProcessStartInfo startInfo = ChildProcessStartInfo.Create(
            Path.Combine(_base, "no-such-program"), [], _base);

        BoundedChild.Run run = await BoundedChild.RunAsync(startInfo, cap: 1000, stderrCap: 1000, deadline: null, Token);

        BoundedChild.Failure failure = Assert.IsType<BoundedChild.Failure>(run.Failure);
        Assert.Equal(BoundedChild.FailureKind.StartFailed, failure.Kind);
    }

    [Fact]
    public async Task RunAsync_APastTheDeadline_IsTimedOutAndKillsTheTreeAsync()
    {
        string pidFile = Path.Combine(_base, "pid");

        // The sleep is a CHILD of the shell: a kill of the shell alone would leave it running.
        BoundedChild.Run run = await BoundedChild.RunAsync(
            Script($"sleep 60 & echo $! > '{pidFile}'; wait"), cap: 1000, stderrCap: 1000, TimeSpan.FromSeconds(1), Token);

        BoundedChild.Failure failure = Assert.IsType<BoundedChild.Failure>(run.Failure);
        Assert.Equal(BoundedChild.FailureKind.TimedOut, failure.Kind);
        await AssertGoneAsync(pidFile);
    }

    [Fact]
    public async Task RunAsync_ACancellation_ThrowsAndKillsTheTreeAsync()
    {
        string pidFile = Path.Combine(_base, "pid");
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            Task<BoundedChild.Run> running = BoundedChild.RunAsync(
                Script($"sleep 60 & echo $! > '{pidFile}'; wait"), cap: 1000, stderrCap: 1000, TimeSpan.FromSeconds(30), cancel.Token);
            await WaitForPidAsync(pidFile);
            await cancel.CancelAsync();
            _ = await running;
        });
        await AssertGoneAsync(pidFile);
    }

    [Theory]
    [InlineData(0L, 1L, "cap")]
    [InlineData(-1L, 1L, "cap")]
    [InlineData(1L, 0L, "stderrCap")]
    [InlineData(1L, -5L, "stderrCap")]
    public async Task RunAsync_ACapThatIsNotPositive_IsRefusedAsync(long cap, long stderrCap, string parameter)
    {
        ArgumentOutOfRangeException refused = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            async () => await BoundedChild.RunAsync(Script("exit 0"), cap, stderrCap, deadline: null, Token));

        Assert.Equal(parameter, refused.ParamName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task RunAsync_ADeadlineThatIsNotPositive_IsRefusedAsync(int seconds)
    {
        ArgumentOutOfRangeException refused = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            async () => await BoundedChild.RunAsync(
                Script("exit 0"), cap: 1, stderrCap: 1, TimeSpan.FromSeconds(seconds), Token));

        Assert.Equal("deadline", refused.ParamName);
    }

    [Fact]
    public async Task RunAsync_ANullStartInfo_IsRefusedAsync()
    {
        _ = await Assert.ThrowsAsync<ArgumentNullException>(
            async () => await BoundedChild.RunAsync(null!, cap: 1, stderrCap: 1, deadline: null, Token));
    }
}
