using System.CommandLine;

namespace Sy11a.Git.Tests;

/// <summary>
/// Runs the command tree in this process with the console captured and the current directory (and, when a stub is given,
/// <c>PATH</c>) set for the run only, so that coverage sees the code. Callers belong to <see cref="InProcessGroup"/>.
/// </summary>
internal static class InProcessGit
{
    public static async Task<GitRun> RunAsync(
        string workingDirectory,
        StubGh? gh,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        string previousDirectory = Directory.GetCurrentDirectory();
        string? previousPath = Environment.GetEnvironmentVariable("PATH");
        Dictionary<string, string?> previousIsolated = GitTool.IsolatedEnvironment.Keys
            .ToDictionary(key => key, key => Environment.GetEnvironmentVariable(key), StringComparer.Ordinal);
        TextWriter previousOut = Console.Out;
        TextWriter previousError = Console.Error;
        await using StringWriter output = new();
        await using StringWriter error = new();
        try
        {
            Directory.SetCurrentDirectory(workingDirectory);
            foreach ((string key, string value) in GitTool.IsolatedEnvironment)
            {
                Environment.SetEnvironmentVariable(key, value);
            }

            if (gh is not null)
            {
                Environment.SetEnvironmentVariable("PATH", gh.Directory + Path.PathSeparator + previousPath);
                OwnershipReadSeam.SetRootOwned();
            }

            Console.SetOut(output);
            Console.SetError(error);
            InvocationConfiguration configuration = new()
            {
                Output = output,
                Error = error,
                EnableDefaultExceptionHandler = false,
            };
            int exitCode = await Program.RunAsync(arguments, configuration, cancellationToken);
            return new GitRun(exitCode, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
            Environment.SetEnvironmentVariable("PATH", previousPath);
            foreach ((string key, string? value) in previousIsolated)
            {
                Environment.SetEnvironmentVariable(key, value);
            }

            OwnershipReadSeam.Reset();
            Directory.SetCurrentDirectory(previousDirectory);
        }
    }
}
