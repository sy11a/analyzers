using System.Reflection;
using Sy11a.Lint.Tests;

namespace Sy11a.Git.Tests;

/// <summary>
/// Runs <c>sy11a-git</c> as a child process (<c>dotnet Sy11a.Git.dll</c>): the command writes to the console directly.
/// </summary>
internal static class GitTool
{
    public static string ToolPath { get; } = Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key is "GitToolPath").Value!;

    /// <summary>
    /// What every run of the tool gets on top of its caller's environment: no user or system git configuration (a signing,
    /// colour or <c>includeIf</c> setting of the machine must not change what a test sees) and no prompt from git or gh. The
    /// fixture isolates its own git calls the same way.
    /// </summary>
    public static IReadOnlyDictionary<string, string> IsolatedEnvironment { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["GIT_CONFIG_GLOBAL"] = "/dev/null",
        ["GIT_CONFIG_NOSYSTEM"] = "1",
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GH_PROMPT_DISABLED"] = "1",
    };

    public static async Task<GitRun> RunAsync(
        string workingDirectory,
        IReadOnlyDictionary<string, string>? environment,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        (_, int exitCode, string output, string error) = await ChildProcess.RunToolAsync(
            workingDirectory,
            ToolPath,
            arguments,
            Isolated(environment),
            TierTimeout.CommandBound,
            cancellationToken);
        return new GitRun(exitCode, output, error);
    }

    // The caller's variables over the isolated ones: a test that sets one of them on purpose wins.
    private static Dictionary<string, string> Isolated(IReadOnlyDictionary<string, string>? environment)
    {
        Dictionary<string, string> merged = new(IsolatedEnvironment, StringComparer.Ordinal);
        foreach ((string key, string value) in environment ?? new Dictionary<string, string>(StringComparer.Ordinal))
        {
            merged[key] = value;
        }

        return merged;
    }
}
