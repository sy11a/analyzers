using System.Diagnostics;
using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// <see cref="ChildProcessStartInfo.CloseStandardInput"/> (#1481) on a real <c>/usr/bin/sleep 60</c>: a child started from
/// <see cref="ChildProcessStartInfo.Create"/> has its stdin pipe closed and keeps running (the answer is null); a child whose
/// stdin was never redirected cannot have it closed, so the call kills the child's tree and answers the reason the callers
/// turn into their could-not-start answer (fail closed, never a run that goes on with a stdin nobody closed). Every row kills
/// what it started in a finally. Unix only (the sleep binary).
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class ChildProcessStartInfoCloseStandardInputTests
{
    private const string Sleep = "/usr/bin/sleep";

    private const string CloseFailure = "could not close the child's standard input (#1481): ";

    private static readonly TimeSpan _exitBound = TimeSpan.FromSeconds(20);

    private static Process StartSleep(bool redirectStandardInput)
    {
        Assert.SkipUnless(File.Exists(Sleep), $"this host has no {Sleep}");
        ProcessStartInfo startInfo = ChildProcessStartInfo.Create(Sleep, ["60"], Path.GetTempPath());
        startInfo.RedirectStandardInput = redirectStandardInput;
        return Process.Start(startInfo) ?? throw new InvalidOperationException("sleep did not start");
    }

    // Kills what the row started, if it still runs, and waits for its exit on a bound.
    private static void Stop(Process process)
    {
        BuildProcess.KillProcessTree(process);
        _ = process.WaitForExit(_exitBound);
    }

    [Fact]
    public void ARedirectedStandardInput_IsClosedAndTheChildKeepsRunning()
    {
        using Process process = StartSleep(redirectStandardInput: true);
        try
        {
            string? failure = ChildProcessStartInfo.CloseStandardInput(process);

            Assert.Null(failure);
            Assert.False(process.HasExited, "a close that succeeded killed the child");
        }
        finally
        {
            Stop(process);
        }
    }

    [Fact]
    public void AStandardInputThatCannotBeClosed_KillsTheChildAndAnswersTheReason()
    {
        using Process process = StartSleep(redirectStandardInput: false);
        try
        {
            string? failure = ChildProcessStartInfo.CloseStandardInput(process);

            Assert.NotNull(failure);
            Assert.StartsWith(CloseFailure, failure, StringComparison.Ordinal);
            Assert.True(failure.Length > CloseFailure.Length, "the answer carries no reason: " + failure);
            Assert.True(process.WaitForExit(_exitBound), "the child whose stdin could not be closed is still running");
        }
        finally
        {
            Stop(process);
        }
    }

    [Fact]
    public void ANullProcess_IsRefused()
    {
        ArgumentNullException refused = Assert.Throws<ArgumentNullException>(() => ChildProcessStartInfo.CloseStandardInput(null!));

        Assert.Equal("process", refused.ParamName);
    }
}
