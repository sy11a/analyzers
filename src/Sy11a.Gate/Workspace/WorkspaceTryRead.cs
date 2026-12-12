namespace Sy11a.Gate.Workspace;

// The shared read-or-fail callback (case 0006 R-080; #525): the
// type-specific read the caller's ReadOrFail forwards to.
public delegate bool WorkspaceTryRead<T>(string workspaceFullPath, out IReadOnlyList<T> items, out string? error);
