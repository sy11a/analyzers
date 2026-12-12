namespace Sy11a.Gate;

// One workspace load's plan (ToolLoadSandbox.Prepare): the sandbox and the
// real path of the tool directory it binds read-only, the path the caller
// starts the child from.
public sealed record ToolLoadPlan(BuildSandbox Sandbox, string ToolDirectory);
