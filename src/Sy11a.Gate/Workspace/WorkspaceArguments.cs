namespace Sy11a.Gate.Workspace;

// The arguments a profile-mode command reads from its own input: the
// workspace directory and the base-ref override (null when the command
// line names none - the prologue then takes gate.json's target branch).
public readonly record struct WorkspaceArguments(string Workspace, string? BaseRef);
