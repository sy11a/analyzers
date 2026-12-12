using System.CommandLine;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Tests;

/// <summary>
/// Runs the command tree in this process with the console captured, as the <c>--workspace</c> tests do. <c>RunAsync</c> callers belong to the environment collection (an in-process load replaces the process environment) and <c>RunInAsync</c> callers to the current-directory collection.
/// The load child of such a run starts from the plain tool build (<see cref="ArchTool.ToolPath"/>), not from this test host's own
/// copy of the tool assembly, which coverage instruments in place and whose exit hook fails in the load sandbox (PR #1427).
/// </summary>
public static class WorkspaceRunner
{
    internal static async Task<CommandRun> RunAsync(CancellationToken cancellationToken, params string[] arguments)
    {
        using IDisposable tool = LoadChildProcess.UseToolAssembly(ArchTool.ToolPath);
        using ConsoleCapture console = new();
        InvocationConfiguration configuration = new()
        {
            Output = Console.Out,
            Error = Console.Error,
            EnableDefaultExceptionHandler = false,
        };
        int exitCode = await Program.BuildRoot().Parse(arguments).InvokeAsync(configuration, cancellationToken);
        return new CommandRun(exitCode, console.Output, console.Error);
    }

    /// <summary>
    /// Like <see cref="RunAsync"/> with the current directory set to <paramref name="directory"/> for the duration of the run.
    /// </summary>
    internal static async Task<CommandRun> RunInAsync(string directory, CancellationToken cancellationToken, params string[] arguments)
    {
        string previous = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(directory);
        try
        {
            return await RunAsync(cancellationToken, arguments);
        }
        finally
        {
            Directory.SetCurrentDirectory(previous);
        }
    }
}
