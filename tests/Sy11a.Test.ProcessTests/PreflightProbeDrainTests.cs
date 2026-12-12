using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// The preflight probe's drains after the exit are bounded (#1222): a fake probe that exits 0 while a grandchild it started
/// still holds its stdout and stderr leaves pipes that never reach end-of-file. The probe's cap covers those drains too, so
/// the probe has failed (false) once the cap fires; it never waits for that end-of-file with a token nobody can fire. The
/// cap is the internal seam of the probe (milliseconds here, 30 s in production) and decides the row, with a hang guard
/// well past it. The fake is a shell script, so the class is for Unix hosts.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class PreflightProbeDrainTests : IDisposable
{
    private static readonly TimeSpan _cap = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan _hangGuard = TimeSpan.FromSeconds(30);

    private readonly string _directory = Directory.CreateTempSubdirectory("sy11a-preflight-drain-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string GrandchildPidFile => Path.Combine(_directory, "grandchild.pid");

    public void Dispose()
    {
        KillGrandchild();
        Directory.Delete(_directory, recursive: true);
    }

    private void KillGrandchild()
    {
        if (!File.Exists(GrandchildPidFile))
        {
            return;
        }

        string text = File.ReadAllText(GrandchildPidFile).Trim();
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid))
        {
            return;
        }

        try
        {
            using Process grandchild = Process.GetProcessById(pid);
            grandchild.Kill();
        }
        catch (ArgumentException)
        {
            // already gone
        }
        catch (InvalidOperationException)
        {
            // already gone
        }
    }

    [Fact]
    public async Task AProbeWhoseGrandchildHoldsThePipes_FailsByTheCapAfterTheExitAsync()
    {
        string path = Path.Combine(_directory, "probe");
        await File.WriteAllTextAsync(
            path,
            "#!/bin/sh\n"
            + "sleep 300 &\n"
            + "echo $! > '" + GrandchildPidFile + "'\n"
            + "exit 0\n",
            Token);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        ProcessStartInfo startInfo = new(path)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        bool succeeded = await PreflightChecks.ProbeSucceedsAsync(startInfo, _cap, Token).WaitAsync(_hangGuard, TimeProvider.System, Token);

        Assert.False(succeeded, "a probe whose pipes never closed answered as a probe that succeeded");
        Assert.True(File.Exists(GrandchildPidFile), "the fake probe did not start the grandchild that holds the pipes");
    }
}
