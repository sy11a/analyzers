using System.Reflection;
using Sy11a.Lint.Tests;

namespace Sy11a.Deps.Tests;

/// <summary>
/// Runs <c>sy11a-deps</c> as a child process (<c>dotnet Sy11a.Deps.dll</c>): the entry point and the real <c>PATH</c> search.
/// </summary>
internal static class DepsTool
{
    public static string ToolPath { get; } = Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key is "DepsToolPath").Value!;

    public static async Task<DepsRun> RunAsync(
        string workingDirectory,
        IReadOnlyDictionary<string, string>? environment,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        (_, int exitCode, string output, string error) = await ChildProcess.RunToolAsync(
            workingDirectory,
            ToolPath,
            arguments,
            environment,
            TierTimeout.CommandBound,
            cancellationToken);
        return new DepsRun(exitCode, output, error);
    }
}
