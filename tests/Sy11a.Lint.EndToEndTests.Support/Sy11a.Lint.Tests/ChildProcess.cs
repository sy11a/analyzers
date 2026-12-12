using System.Diagnostics;
using System.Text;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The child processes the end-to-end tests start (<c>dotnet</c> and the tools it runs): their environment and their run to
/// the end. Shared by the lint's harnesses and, linked, by the sy11a-test end-to-end tests, the analyzer package tests and
/// the sy11a-arch tests.
/// </summary>
public static class ChildProcess
{
    private const string HttpCacheVariable = "NUGET_HTTP_CACHE_PATH";

    private static readonly Lazy<string> _httpCache = new(() => CreateHttpCache(), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// The private NuGet http cache of this test process (issue #399), created on first use and deleted when the process ends.
    /// </summary>
    public static string HttpCacheDirectory => _httpCache.Value;

    /// <summary>
    /// A <c>dotnet</c> start info with redirected output and the given arguments, run in <paramref name="workingDirectory"/>
    /// (the test host's own directory when null).
    /// </summary>
    public static ProcessStartInfo DotnetStartInfo(string? workingDirectory, IEnumerable<string> arguments)
        => StartInfo("dotnet", workingDirectory, arguments);

    /// <summary>
    /// A start info for <paramref name="fileName"/> with redirected output and the given arguments, run in
    /// <paramref name="workingDirectory"/> (the test host's own directory when null).
    /// </summary>
    public static ProcessStartInfo StartInfo(string fileName, string? workingDirectory, IEnumerable<string> arguments)
    {
        ProcessStartInfo startInfo = new(fileName)
        {
            WorkingDirectory = workingDirectory ?? string.Empty,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    /// <summary>
    /// No MSBuild state inherited from the test host's own build, no logo, no telemetry, no node reuse, and this process's
    /// private NuGet http cache (<see cref="HttpCacheDirectory"/>) instead of the user-wide one, which concurrent restores of
    /// parallel test processes break; the entries of <paramref name="environment"/> are set last, so they win. The global
    /// packages folder stays shared: concurrent restores into it are safe, and it saves the downloads.
    /// </summary>
    public static void SetDotnetEnvironment(ProcessStartInfo startInfo, IReadOnlyDictionary<string, string>? environment)
    {
        foreach (string? key in startInfo.Environment.Keys.Where(k => k.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _ = startInfo.Environment.Remove(key);
        }

        startInfo.Environment["DOTNET_NOLOGO"] = "1";
        startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        if (environment?.ContainsKey(HttpCacheVariable) is not true)
        {
            startInfo.Environment[HttpCacheVariable] = HttpCacheDirectory;
        }

        foreach (KeyValuePair<string, string> entry in environment ?? new Dictionary<string, string>(StringComparer.Ordinal))
        {
            startInfo.Environment[entry.Key] = entry.Value;
        }
    }

    /// <summary>
    /// Runs a tool's built dll with <c>dotnet</c> in the gate's child environment (see <see cref="SetDotnetEnvironment"/>) and
    /// returns the command line it ran, with the exit code and the output.
    /// </summary>
    public static async Task<(string CommandLine, int ExitCode, string Output, string Error)> RunToolAsync(
        string? workingDirectory,
        string toolDll,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = DotnetStartInfo(workingDirectory, [toolDll, .. arguments]);
        SetDotnetEnvironment(startInfo, environment);
        string commandLine = "dotnet " + string.Join(' ', startInfo.ArgumentList);
        (int exitCode, string output, string error) = await RunToEndAsync(startInfo, commandLine, timeout, cancellationToken);
        return (commandLine, exitCode, output, error);
    }

    /// <summary>
    /// The start of a clean <c>dotnet build</c> of <paramref name="project"/> with <paramref name="dotnet"/> that writes the
    /// binlog <paramref name="binlog"/> with the task inputs in it (<c>MSBUILDLOGTASKINPUTS</c>), in the gate's child
    /// environment (see <see cref="SetDotnetEnvironment"/>), with <paramref name="extraArguments"/> after the build's own;
    /// the caller runs it with <see cref="RunToEndAsync"/>.
    /// </summary>
    public static ProcessStartInfo BinlogBuildStartInfo(
        string dotnet,
        string project,
        string binlog,
        IEnumerable<string> extraArguments)
    {
        ProcessStartInfo startInfo = StartInfo(
            dotnet,
            Path.GetDirectoryName(project),
            ["build", project, "--no-incremental", "-nologo", "-noAutoResponse", "-nodeReuse:false", "-bl:" + binlog, .. extraArguments]);
        SetDotnetEnvironment(startInfo, new Dictionary<string, string>(StringComparer.Ordinal) { ["MSBUILDLOGTASKINPUTS"] = "1" });
        return startInfo;
    }

    /// <summary>
    /// Runs the process to its end and returns its exit code, stdout and stderr. When it outlives <paramref name="timeout"/>
    /// or the token is cancelled, its whole tree is killed and a <see cref="TimeoutException"/> names <paramref name="what"/> and
    /// carries the output so far. <paramref name="start"/> replaces the plain <c>Process.Start()</c> when given; the lease it
    /// returns is disposed after the process has exited and its output is read.
    /// </summary>
    public static async Task<(int ExitCode, string Output, string Error)> RunToEndAsync(
        ProcessStartInfo startInfo,
        string what,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        Func<Process, Task<IDisposable>>? start = null)
    {
        StringBuilder output = new();
        StringBuilder error = new();
        using Process process = new() { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => Append(output, e.Data);
        process.ErrorDataReceived += (_, e) => Append(error, e.Data);

        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);

        using IDisposable? lease = start is null ? null : await start(process);
        if (start is null)
        {
            _ = process.Start();
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException ex)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            throw new TimeoutException(
                $"'{what}' did not finish within {timeout} (or was cancelled)." + Environment.NewLine
                + "stdout:" + Environment.NewLine + Snapshot(output) + "stderr:" + Environment.NewLine + Snapshot(error),
                ex);
        }

        await process.WaitForExitAsync(cancellationToken);
        return (process.ExitCode, Snapshot(output), Snapshot(error));
    }

    private static string CreateHttpCache()
    {
        string root = PrivateHttpCache.Root(
            Environment.GetEnvironmentVariable("XDG_CACHE_HOME"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        string folder = PrivateHttpCache.Create(root, Environment.ProcessId, DateTime.UtcNow);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => PrivateHttpCache.Delete(folder);
        return folder;
    }

    private static void Append(StringBuilder builder, string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (builder)
        {
            _ = builder.AppendLine(line);
        }
    }

    private static string Snapshot(StringBuilder builder)
    {
        lock (builder)
        {
            return builder.ToString();
        }
    }
}
