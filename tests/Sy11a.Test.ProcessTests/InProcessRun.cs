using System.Runtime.Versioning;
using Sy11a.Cli.SmallTests;
using Sy11a.Lint.Tests;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// The pieces the in-process rows of sy11a-test's commands share (#1369 S4-1b, one copy instead of one per class, SYA1201):
/// <c>check</c> with the tier filter on <c>large</c> (the selected projects are not run, so
/// no build output or test host is needed), a commit of the whole tree, and an executable stand-in script. The console
/// redirect is process wide: the callers sit in the serial console or environment collection.
/// </summary>
internal static class InProcessRun
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// <c>check --full</c> or <c>check --affected</c> against <paramref name="baseRef"/> in this process, writing the SARIF to
    /// <paramref name="output"/> (an earlier one is deleted first): the exit code, stdout, stderr and the SARIF (empty when
    /// none was written).
    /// </summary>
    public static async Task<(int ExitCode, string Stdout, string Stderr, string Report)> CheckAsync(string solution, string output, bool affected, string? baseRef, bool noBuild = true)
    {
        if (File.Exists(output))
        {
            File.Delete(output);
        }

        CheckRunOptions options = new(new TestTierFilter(["large"]), NoBuild: noBuild);
        (int exitCode, string stdout, string stderr) = await ConsoleCapture.RunAsync(async () => await CheckCommand.RunAsync(solution, output, affected, baseRef, options, Token));
        string report = File.Exists(output) ? await File.ReadAllTextAsync(output, Token) : string.Empty;
        return (exitCode, stdout, stderr, report);
    }

    /// <summary>
    /// Stages and commits the whole tree of <paramref name="repository"/>.
    /// </summary>
    public static async Task CommitAllAsync(string repository, string message)
    {
        _ = await Git.RunAsync(repository, "add", "-A");
        _ = await Git.RunAsync(repository, "commit", "-q", "-m", message);
    }

    /// <summary>
    /// Writes <paramref name="script"/> to <paramref name="path"/> as an owner-executable file and returns the path.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    public static string WriteExecutable(string path, string script)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, script);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }
}
