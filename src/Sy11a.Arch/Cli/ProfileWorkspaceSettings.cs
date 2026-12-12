using Sy11a.Gate.Workspace;

namespace Sy11a.Arch.Cli;

// The result of `ProfileWorkspace.LoadAsync`: the resolved workspace path
// (a copy of what the caller passed, after `Path.GetFullPath`) and the parsed
// `WorkspaceSettings`. Callers use the path to build `ManifestLocation`'s
// input, and the settings to read the solution, build properties, repository
// and engine version gate.json carries.
internal sealed record ProfileWorkspaceSettings(string WorkspaceFullPath, WorkspaceSettings Settings);