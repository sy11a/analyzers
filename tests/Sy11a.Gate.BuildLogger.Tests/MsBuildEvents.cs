using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger.Tests;

// Builds the MSBuild events the tests raise.
internal static class MsBuildEvents
{
    public static BuildEventContext Context(int projectContextId, int targetId = 1, int taskId = 1, int evaluationId = 1)
        => new(submissionId: 1, nodeId: 1, evaluationId, projectInstanceId: projectContextId, projectContextId, targetId, taskId);

    public static ProjectStartedEventArgs ProjectStarted(string projectFile, params (string Name, string Value)[] globals)
        => ProjectStarted(projectFile, parent: null, globals);

    // A project started by `parent`'s project context; null parent is the root of the build.
    public static ProjectStartedEventArgs ProjectStarted(string projectFile, BuildEventContext? parent, params (string Name, string Value)[] globals)
    {
        Dictionary<string, string> properties = [with(StringComparer.Ordinal)];
        foreach ((string name, string value) in globals)
        {
            properties[name] = value;
        }

        return new ProjectStartedEventArgs(
            projectId: 1, message: string.Empty, helpKeyword: string.Empty, projectFile, targetNames: "Build",
            properties: null, items: null, parentBuildEventContext: parent, globalProperties: properties, toolsVersion: "Current");
    }

    public static TargetStartedEventArgs TargetStarted(string targetName)
        => new(message: string.Empty, helpKeyword: string.Empty, targetName, projectFile: "p.csproj", targetFile: "p.targets");

    public static TaskStartedEventArgs TaskStarted(string taskName, string assemblyLocation)
    {
        return new TaskStartedEventArgs(
            message: string.Empty, helpKeyword: string.Empty, projectFile: "p.csproj", taskFile: "p.targets", taskName, assemblyLocation);
    }

    public static TaskFinishedEventArgs TaskFinished(string taskName, bool succeeded = true)
    {
        return new TaskFinishedEventArgs(
            message: string.Empty, helpKeyword: string.Empty, projectFile: "p.csproj", taskFile: "p.targets", taskName, succeeded);
    }

    public static ProjectFinishedEventArgs ProjectFinished(string projectFile, bool succeeded = true)
        => new(message: string.Empty, helpKeyword: string.Empty, projectFile, succeeded);

    public static BuildFinishedEventArgs BuildFinished(bool succeeded = true)
        => new(message: string.Empty, helpKeyword: string.Empty, succeeded);

    public static TaskCommandLineEventArgs CommandLine(string commandLine, string taskName)
        => new(commandLine, taskName, MessageImportance.Low);

    public static TaskParameterEventArgs TaskInput(string parameterName, System.Collections.IList items)
        => new(TaskParameterMessageKind.TaskInput, parameterName, propertyName: string.Empty, itemType: string.Empty, items, logItemMetadata: true, DateTime.MinValue);

    public static ProjectEvaluationFinishedEventArgs EvaluationFinished(
        System.Collections.IEnumerable? properties, System.Collections.IEnumerable? items)
    {
        return new ProjectEvaluationFinishedEventArgs(message: "evaluated")
        {
            Properties = properties,
            Items = items,
        };
    }

    public static BuildErrorEventArgs Error(string code, string file, int line, int column, string message)
    {
        return new BuildErrorEventArgs(
            subcategory: string.Empty, code, file, line, column, endLineNumber: 0, endColumnNumber: 0, message, helpKeyword: string.Empty, senderName: "test");
    }

    // The warning carries the fields the error carries, so it reads them back from one error
    // instead of writing them a second time.
    public static BuildWarningEventArgs Warning(string code, string file, int line, int column, string message)
    {
        BuildErrorEventArgs error = Error(code, file, line, column, message);
        return new BuildWarningEventArgs(
            error.Subcategory, error.Code, error.File, error.LineNumber, error.ColumnNumber,
            error.EndLineNumber, error.EndColumnNumber, error.Message, error.HelpKeyword, error.SenderName);
    }
}
