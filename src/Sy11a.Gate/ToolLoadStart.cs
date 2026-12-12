namespace Sy11a.Gate;

// Where one tool load child starts (#1369 S4-2a, ToolLoadRun.PlanAsync):
// `Sandbox` the plan of ToolLoadSandbox on Linux, null off the sandboxed
// platform (decision 0009); `ToolDirectory` the tool directory's REAL path,
// the one bound read-only, which the caller starts the child from; and
// `WorkingDirectory` the repository the plan binds (#1473) or, unsandboxed,
// the caller's own working directory.
public sealed record ToolLoadStart(BuildSandbox? Sandbox, string ToolDirectory, string WorkingDirectory);
