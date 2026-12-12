using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The synchronous twin of the shared busy-file retry (#1222), for the start sites that wait synchronously: the same bound
/// (5 attempts), the same schedule (10, 20, 40 and 80 ms, handed to the pause seam), only ETXTBSY retried, and a start that
/// answers false is the could-not-start null with no retry. The first row uses a real ETXTBSY: the launcher is held open for
/// writing until the pause after the failed attempt. Unix only.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class ProcessStartRetrySyncTests : IDisposable
{
    private const int TextFileBusy = 26;

    private const int NoSuchFile = 2;

    private readonly string _directory = Directory.CreateTempSubdirectory("sy11a-retry-sync-").FullName;

    private readonly List<TimeSpan> _pauses = [];

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static ProcessStartInfo StartInfo(string program)
    {
        return new ProcessStartInfo(program)
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
    }

    [Fact]
    public void ABusyLauncher_IsStartedAgainAfterThePauseThatFreesIt()
    {
        using FileStream writer = BusyExecutable.Create(_directory, "tool", "echo started", out string tool);

        using Process? process = ProcessStartRetry.Start(StartInfo(tool), process => process.Start(), pause =>
        {
            _pauses.Add(pause);
            writer.Dispose();
        });

        Assert.NotNull(process);
        Assert.Equal("started", process.StandardOutput.ReadToEnd().Trim());
        process.WaitForExit();
        Assert.Equal([TimeSpan.FromMilliseconds(10)], _pauses);
    }

    [Fact]
    public void BusyStartsPastTheBound_ThrowTheLastOneAfterFiveAttempts()
    {
        int starts = 0;

        Win32Exception thrown = Assert.Throws<Win32Exception>(
            () => ProcessStartRetry.Start(StartInfo("/bin/true"), _ => ++starts > 0 ? throw new Win32Exception(TextFileBusy) : true, pause => _pauses.Add(pause)));

        Assert.Equal(TextFileBusy, thrown.NativeErrorCode);
        Assert.Equal(5, starts);
        Assert.Equal([10, 20, 40, 80], _pauses.Select(pause => (int)pause.TotalMilliseconds));
    }

    [Fact]
    public void AnotherErrno_IsThrownWithoutARetry()
    {
        int starts = 0;

        _ = Assert.Throws<Win32Exception>(
            () => ProcessStartRetry.Start(StartInfo("/bin/true"), _ => ++starts > 0 ? throw new Win32Exception(NoSuchFile) : true, pause => _pauses.Add(pause)));

        Assert.Equal(1, starts);
        Assert.Empty(_pauses);
    }

    [Fact]
    public void AStartThatAnswersFalse_IsNullWithoutARetry()
    {
        int starts = 0;

        Process? process = ProcessStartRetry.Start(StartInfo("/bin/true"), _ => ++starts < 0, pause => _pauses.Add(pause));

        Assert.Null(process);
        Assert.Equal(1, starts);
        Assert.Empty(_pauses);
    }
}
