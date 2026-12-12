using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The sandbox probe's drains after the exit are bounded (#1222): a fake bwrap that exits 0 while a grandchild it started
/// still holds the probe's stdout and stderr leaves pipes that never reach end-of-file. The probe's 30 s cap covers those
/// drains too, so the answer is "no sandbox" (false) once the cap fires; it never waits for that end-of-file with a token
/// nobody can fire. No cancellation decides the row (a cancel can land before the exit is seen and prove nothing): the cap
/// itself answers, and a hang guard well past it bounds the call. The cap is the internal seam of the probe (milliseconds
/// here, 30 s in production), so the row does not wait real seconds. The fake is a shell script, so the class is for Unix hosts.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class BuildSandboxProbeDrainTests : IDisposable
{
    // The cap the row gives the probe, and a hang guard well past it.
    private static readonly TimeSpan _cap = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan _hangGuard = TimeSpan.FromSeconds(30);

    private readonly string _directory = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-probe-drain-").FullName);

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

    // A bwrap that ignores its arguments, starts a grandchild that inherits both pipes and outlives it, and exits 0.
    private string PlantPipeHoldingBwrap()
    {
        string path = Path.Combine(_directory, "bwrap");
        File.WriteAllText(
            path,
            "#!/bin/sh\n"
            + "sleep 300 &\n"
            + "echo $! > '" + GrandchildPidFile + "'\n"
            + "exit 0\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [Fact]
    public async Task AProbeWhoseGrandchildHoldsThePipes_IsAnsweredByTheCapAfterTheExitAsync()
    {
        Assert.True(BuildSandboxProbe.IsSupportedPlatform && BuildSandboxProbe.ResolveTrueExecutable() is not null, "the probe needs Linux and a fixed true");
        string bwrap = PlantPipeHoldingBwrap();

        bool available = await BuildSandboxProbe.IsAvailableAsync(bwrap, _cap, Token).WaitAsync(_hangGuard, TimeProvider.System, Token);

        Assert.False(available, "a probe whose pipes never closed answered that the sandbox is available");
        Assert.True(File.Exists(GrandchildPidFile), "the fake bwrap did not start the grandchild that holds the pipes");
    }
}
