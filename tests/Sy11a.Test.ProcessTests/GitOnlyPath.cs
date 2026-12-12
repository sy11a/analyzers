using System.Runtime.Versioning;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// #1369 S4-1b: the PATH of a run on a host without bwrap. A sy11a-test run resolves git from the PATH before anything else
/// (the entry's repository probe, the change set), so an empty PATH would end it there; this PATH holds git alone, so the run
/// reaches its sandbox decision, which finds no bwrap (nor setpriv, unshare or pasta). The git is an exec wrapper around the
/// host's own, not a link, and the ownership seam answers it as root-owned (<see cref="OwnershipReadSeam"/>): the caller sets
/// the seam and resets it in a finally (RunWithAsync does both). The directory must lie outside the repository under test and the current directory,
/// whose PATH entries GitExecutable drops. <c>beforeExec</c> is shell run before the wrapper hands over to the host's git (a
/// stand-in that fails one call, say), empty for a plain pass-through.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static class GitOnlyPath
{
    public static string Under(string parent, string beforeExec = "")
    {
        string hostGit = GitExecutable.Resolve() ?? throw new InvalidOperationException("no git on the host's PATH");
        string bin = Path.Combine(parent, "git-only-bin");
        _ = InProcessRun.WriteExecutable(Path.Combine(bin, "git"), $"#!/bin/sh\n{beforeExec}exec '{hostGit}' \"$@\"\n");
        return bin;
    }

    /// <summary>
    /// Runs <paramref name="run"/> with the PATH set to that git alone (a folder under <paramref name="parent"/>) and the
    /// ownership seam answering it as root-owned; both are put back after it.
    /// </summary>
    public static async Task<T> RunWithAsync<T>(string parent, string beforeExec, Func<Task<T>> run)
    {
        string? hostPath = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", Under(parent, beforeExec));
        OwnershipReadSeam.Set(static _ => (Uid: 0u, Mode: 0u));
        try
        {
            return await run();
        }
        finally
        {
            OwnershipReadSeam.Reset();
            Environment.SetEnvironmentVariable("PATH", hostPath);
        }
    }
}
