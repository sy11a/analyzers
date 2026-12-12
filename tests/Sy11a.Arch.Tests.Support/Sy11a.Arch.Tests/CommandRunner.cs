using System.Diagnostics;
using Sy11a.Lint.Tests;

namespace Sy11a.Arch.Tests;

/// <summary>
/// Runs one child process to completion with a timeout, the way the other test assemblies run <c>dotnet</c>.
/// </summary>
internal static class CommandRunner
{
    private static readonly TimeSpan _timeout = TierTimeout.CommandBound;

    /// <summary>
    /// No variables over the child environment.
    /// </summary>
    public static IReadOnlyDictionary<string, string> NoEnvironment { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    public static async Task<CommandRun> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = ChildProcess.StartInfo(fileName, workingDirectory, arguments);
        startInfo.CreateNoWindow = true;

        // Do not inherit MSBuild state from the test host's own build; ChildProcess drops the MSBUILD* variables.
        _ = startInfo.Environment.Remove("DOTNET_HOST_PATH");
        Dictionary<string, string> entries = new(StringComparer.Ordinal) { ["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1" };
        foreach ((string key, string value) in environment)
        {
            entries[key] = value;
        }

        ChildProcess.SetDotnetEnvironment(startInfo, entries);

        using Process process = Process.Start(startInfo)!;
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        Task<string> output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        Task<string> error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        return new CommandRun(process.ExitCode, await output, await error);
    }
}
