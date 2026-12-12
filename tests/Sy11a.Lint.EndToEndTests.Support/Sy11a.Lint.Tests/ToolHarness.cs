using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Sy11a.Gate;

namespace Sy11a.Lint.Tests;

/// <summary>
/// Runs the real sy11a-lint process and reads its SARIF.
/// </summary>
public static class ToolHarness
{
    private static readonly TimeSpan _runTimeout = TierTimeout.CommandBound;

    private static readonly JsonSchema _schema = SarifSchema.Instance;

    public static async Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? environment = null, string? toolDirectory = null, IReadOnlyList<string>? wrapper = null, string? workingDirectory = null)
    {
        ProcessStartInfo startInfo = StartInfoFor(arguments, environment, toolDirectory, wrapper, workingDirectory);
        string commandLine = startInfo.FileName + " " + string.Join(' ', startInfo.ArgumentList);
        // bwrap's --die-with-parent is PR_SET_PDEATHSIG, which Linux fires when the forking THREAD exits; a thread-pool thread
        // retires after about 20 s idle, so a long-lived wrapper is started from a dedicated thread that lives as long as the run.
        Func<Process, Task<IDisposable>>? start = wrapper?.Contains("--die-with-parent", StringComparer.Ordinal) is true ? StartOnDedicatedThreadAsync : null;
        (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(startInfo, commandLine, _runTimeout, TestContext.Current.CancellationToken, start);
        return new ToolRun(commandLine, exitCode, output, error, string.Empty, SarifNode: null);
    }

    private static async Task<IDisposable> StartOnDedicatedThreadAsync(Process process)
    {
        DedicatedThreadProcessStarter.ProcessStartLease? lease = await DedicatedThreadProcessStarter.StartAsync(process);
        return lease ?? throw new InvalidOperationException("the wrapper process did not start");
    }

    // A wrapper is a command prefix (for example a bwrap line) the tool runs under; null runs `dotnet` directly. The working
    // directory is the process's: a consumer runs the gate from its repository, so a repository fixture passes its root; null
    // is the test host's own directory, which is the tool directory (a read-only root of the build sandbox).
    private static ProcessStartInfo StartInfoFor(IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? environment, string? toolDirectory, IReadOnlyList<string>? wrapper, string? workingDirectory)
    {
        string dll = Path.Combine(toolDirectory ?? AppContext.BaseDirectory, "Sy11a.Lint.dll");
        ProcessStartInfo startInfo = wrapper is { Count: > 0 }
            ? ChildProcess.StartInfo(wrapper[0], workingDirectory, [.. wrapper.Skip(1), "dotnet", dll, .. arguments])
            : ChildProcess.DotnetStartInfo(workingDirectory, [dll, .. arguments]);
        ChildProcess.SetDotnetEnvironment(startInfo, environment);
        return startInfo;
    }

    /// <summary>
    /// Loads the SARIF the run wrote and asserts it validates against the schema.
    /// </summary>
    public static ToolRun LoadSarif(ToolRun run, string sarifPath)
    {
        Assert.True(File.Exists(sarifPath), "no SARIF written (exit code " + run.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + (run.FirstProblem() is { } problem ? ": " + problem : string.Empty) + ")." + Environment.NewLine + run.Describe());
        JsonNode sarif = JsonNode.Parse(File.ReadAllText(sarifPath))!;
        EvaluationResults validation = _schema.Evaluate(
            JsonSerializer.SerializeToElement(sarif),
            new EvaluationOptions { OutputFormat = OutputFormat.List });
        Assert.True(validation.IsValid, "SARIF does not match the schema:" + Environment.NewLine + sarif.ToJsonString());
        return run.With(sarifPath, sarif);
    }

    public static JsonNode Invocation(JsonNode sarif) => sarif["runs"]![0]!["invocations"]![0]!;

    public static JsonNode? Prop(JsonNode sarif, string name) => Invocation(sarif)["properties"]![name];

    public static string? Property(JsonNode sarif, string name) => (string?)Prop(sarif, name);

    public static JsonNode[] Results(JsonNode sarif) =>
        [.. sarif["runs"]![0]!["results"]!.AsArray().Select(n => n!)];

    public static JsonNode[] Notifications(JsonNode sarif)
    {
        JsonArray notifications = Invocation(sarif)["toolExecutionNotifications"]?.AsArray() ?? [];
        return [.. notifications.Select(n => n!)];
    }

    public static string FindRepositoryRoot() => RepositoryRoot.Find();

    /// <summary>
    /// Copies the tool's own files (every file next to Sy11a.Lint.dll, without the fixture and satellite folders) into a new
    /// directory, so a test can change a file there - the shared test output must stay as the build wrote it.
    /// </summary>
    public static string CopyTool(string destination)
    {
        _ = Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(AppContext.BaseDirectory))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }

        return destination;
    }

    public static void CopyDirectory(string source, string destination) => TestDirectories.Copy(source, destination);
}
