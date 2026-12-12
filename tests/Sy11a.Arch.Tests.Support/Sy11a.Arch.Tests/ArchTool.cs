using System.Reflection;

namespace Sy11a.Arch.Tests;

/// <summary>
/// Runs <c>sy11a-arch</c> as a child process (<c>dotnet Sy11a.Arch.dll</c>): the commands write to the console directly,
/// and MSBuildLocator must register in a process of its own.
/// </summary>
public static class ArchTool
{
    public static string ToolPath { get; } = Assembly.GetEntryAssembly()!
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key is "ArchToolPath").Value!;

    internal static async Task<CommandRun> RunAsync(string workingDirectory, CancellationToken cancellationToken, params string[] arguments)
    {
        CommandRun run = await CommandRunner.RunAsync("dotnet", [ToolPath, .. arguments], workingDirectory, CommandRunner.NoEnvironment, cancellationToken);

        // A tool that crashed prints the runtime's "Unhandled exception." and exits with whatever the crash left: fail the
        // run on it here, not later on an exit code or an output line that a crash can happen to match.
        Assert.False(run.Error.Contains("Unhandled exception.", StringComparison.Ordinal), "sy11a-arch crashed: " + run.Describe());
        return run;
    }

    /// <summary>
    /// Runs <paramref name="arguments"/> on the solution <see cref="FixtureSolutions.WithUnloadableProject"/> writes for
    /// <paramref name="kind"/> and asserts that the load fails closed (#1320): exit code 2, <paramref name="words"/>, and the
    /// project named with its load reason in the text <paramref name="stream"/> picks, so a failed restore (which also exits 2
    /// and names the project) does not pass.
    /// </summary>
    internal static async Task<CommandRun> AssertLoadFailsAsync(TempDirectory directory, string kind, string words, Func<CommandRun, string> stream, params string[] arguments)
    {
        (string solution, string projectFile) = FixtureSolutions.WithUnloadableProject(directory, kind);

        CommandRun run = await RunAsync(directory.Path, TestContext.Current.CancellationToken, [.. arguments, solution]);

        string text = stream(run);
        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains(words, text, StringComparison.Ordinal);
        Assert.Contains("Cannot open project '", text, StringComparison.Ordinal);
        Assert.Contains(projectFile + "' because", text, StringComparison.Ordinal);
        return run;
    }
}
