using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger.Tests;

// A logger wired to a FakeEventSource and a record path in a temporary directory.
internal sealed class LoggerHarness : IDisposable
{
    private readonly TempDirectory _directory = new();

    // `flags` follows the record path in Parameters, e.g. ";hashInputs" (issue #478); the default is a flag the logger ignores.
    public LoggerHarness(string flags = ";ignored")
    {
        RecordPath = _directory.Combine("out", "record.json");
        Logger = new Sy11aBuildLogger { Parameters = RecordPath + flags };
        Logger.Initialize(Source);
    }

    public Sy11aBuildLogger Logger { get; }

    public FakeEventSource Source { get; } = new();

    public string RecordPath { get; }

    public string Directory => _directory.Path;

    public void Raise(BuildEventArgs e, BuildEventContext? context)
    {
        e.BuildEventContext = context;
        Source.Raise(e);
    }

    // Starts a project, a target in it and a task in that target, all under one project context.
    public BuildEventContext StartTask(
        string taskName, string assemblyLocation = "", int projectContextId = 1, int targetId = 1, int taskId = 1)
    {
        BuildEventContext context = MsBuildEvents.Context(projectContextId, targetId, taskId);
        Raise(MsBuildEvents.ProjectStarted("/work/App/App.csproj", ("TargetFramework", "net10.0")), context);
        Raise(MsBuildEvents.TargetStarted("CoreCompile"), context);
        Raise(MsBuildEvents.TaskStarted(taskName, assemblyLocation), context);
        return context;
    }

    public BuildEvidence ShutdownAndRead()
    {
        Logger.Shutdown();
        return ReadRecord();
    }

    public BuildEvidence ReadRecord()
    {
        using FileStream stream = File.OpenRead(RecordPath);
        return System.Text.Json.JsonSerializer.Deserialize<BuildEvidence>(stream, BuildEvidence.SerializerOptions)!;
    }

    // Raises the evaluation of the project context whose properties throw the failure at every enumeration, so the
    // logger records the failure instead of the properties.
    public void RaiseEvaluationWhosePropertiesThrow(Func<Exception> failure, int projectContextId = 1)
    {
        FlakyEnumerable properties = new(Array.Empty<object>(), failure, int.MaxValue);
        Raise(MsBuildEvents.EvaluationFinished(properties, items: null), MsBuildEvents.Context(projectContextId));
    }

    // The record's logger errors as the gate shows them: the logger writes them raw, and the evidence reader, their one
    // sink, cuts each one and neutralises it once (#1246, opus batch 92985711 minor 3).
    public IReadOnlyList<string> ShownLoggerErrors()
    {
        List<ToolProblem> problems = [];
        _ = BuildEvidenceReader.Read(RecordPath, problems);
        return [.. problems.Select(static problem => problem.Message)];
    }

    // A logger error as one problem line of the reader names it.
    public static string Shown(string text) => "record.json: logger error: " + text;

    public void Dispose() => _directory.Dispose();
}
