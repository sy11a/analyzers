using System.Diagnostics;
using System.Reflection;
using Sy11a.Cli;
using Sy11a.Cli.SmallTests;
using Sy11a.Lint.Tests;
using Sy11a.Opsec.Cli;

namespace Sy11a.Opsec.Tests;

/// <summary>
/// Runs <c>sy11a-opsec</c> two ways. <see cref="RunAsync"/> runs the tool's own entry (the shared ToolEntry with the tool's
/// command line) in this process, with the console captured and the current directory and the variables set for the run
/// only, so that coverage sees the command, the inputs and the report writer; its callers belong to
/// <see cref="ProcessStateGroup"/>. <see cref="RunChildAsync(string, string, string[])"/> starts the built tool as a child process
/// (<c>dotnet Sy11a.Opsec.dll</c>), the way the installed tool runs, for the rows that pin the real exit code and streams.
/// </summary>
internal static class OpsecTool
{
    public const string ListVariable = "SY11A_OPSEC_LIST";

    public static string ToolPath { get; } = Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(static a => a.Key is "OpsecToolPath").Value!;

    // What every run gets on top of its caller's environment: no user or system git configuration and no prompt.
    private static readonly Dictionary<string, string> _isolated = new(StringComparer.Ordinal)
    {
        ["GIT_CONFIG_GLOBAL"] = "/dev/null",
        ["GIT_CONFIG_NOSYSTEM"] = "1",
        ["GIT_TERMINAL_PROMPT"] = "0",
    };

    /// <summary>
    /// Runs the tool in this process in <paramref name="workingDirectory"/> with <see cref="ListVariable"/> set to
    /// <paramref name="list"/>, or unset when it is null; the directory, the variables and the console are put back after.
    /// </summary>
    public static async Task<OpsecRun> RunAsync(string workingDirectory, string? list, params string[] arguments)
    {
        using ProcessStateScope state = new([ListVariable, .. _isolated.Keys]);
        Directory.SetCurrentDirectory(workingDirectory);
        Environment.SetEnvironmentVariable(ListVariable, list);
        foreach ((string key, string value) in _isolated)
        {
            Environment.SetEnvironmentVariable(key, value);
        }

        (int exitCode, string output, string error) = await ConsoleCapture.RunAsync(
            async () => await ToolEntry.RunAsync("sy11a-opsec", new OpsecToolEntry(), arguments));
        return new OpsecRun(exitCode, output, error);
    }

    /// <summary>
    /// Runs the built tool as a child process in <paramref name="workingDirectory"/> with <see cref="ListVariable"/> set to
    /// <paramref name="list"/>, or removed from the child's environment when it is null.
    /// </summary>
    public static async Task<OpsecRun> RunChildAsync(string workingDirectory, string? list, params string[] arguments)
    {
        (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(
            ChildStartInfo(workingDirectory, list, _isolated, arguments),
            "sy11a-opsec " + string.Join(' ', arguments),
            TierTimeout.CommandBound,
            TestContext.Current.CancellationToken);
        return new OpsecRun(exitCode, output, error);
    }

    /// <summary>
    /// <see cref="RunChildAsync(string, string, string[])"/> with <paramref name="environment"/> set on top of the isolated
    /// one: the variables git hands a hook (GIT_INDEX_FILE) for the rows of the commit index.
    /// </summary>
    public static async Task<OpsecRun> RunChildAsync(string workingDirectory, string? list, IReadOnlyDictionary<string, string> environment, params string[] arguments)
    {
        Dictionary<string, string> all = new(_isolated.Concat(environment), StringComparer.Ordinal);
        (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(
            ChildStartInfo(workingDirectory, list, all, arguments),
            "sy11a-opsec " + string.Join(' ', environment.Keys) + " " + string.Join(' ', arguments),
            TierTimeout.CommandBound,
            TestContext.Current.CancellationToken);
        return new OpsecRun(exitCode, output, error);
    }

    // The start of the built tool in the child environment: the variables on top, the list variable set or removed.
    private static ProcessStartInfo ChildStartInfo(string workingDirectory, string? list, IReadOnlyDictionary<string, string> environment, string[] arguments)
    {
        ProcessStartInfo startInfo = ChildProcess.DotnetStartInfo(workingDirectory, [ToolPath, .. arguments]);
        ChildProcess.SetDotnetEnvironment(startInfo, environment);
        _ = startInfo.Environment.Remove(ListVariable);
        if (list is not null)
        {
            startInfo.Environment[ListVariable] = list;
        }

        return startInfo;
    }
}
