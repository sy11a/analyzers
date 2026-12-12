namespace Sy11a.Gate.Workspace;

// One tool problem of the profile report, carried over from the pipeline's
// ToolProblem (or the gate's own SY-WORKSPACE / SY-GIT / SY-TRUST ids on the
// paths that fail before a CheckReport exists).
public sealed record ProfileProblem(string Id, string Message);
