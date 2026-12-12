namespace Sy11a.Arch.Cli;

internal sealed class ProjectEvaluationException : Exception
{
    public ProjectEvaluationException(string projectPath, string message)
        : base($"could not evaluate {projectPath}: {message}")
    {
        ProjectPath = projectPath;
        Detail = message;
    }

    public string ProjectPath { get; }

    // The evaluation's own message, without the project prefix: the load
    // child records it, and the parent's RecordedProjectEvaluation raises it
    // again with the same wording (#1369 S2b).
    public string Detail { get; }
}
