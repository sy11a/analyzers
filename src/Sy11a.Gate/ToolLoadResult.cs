namespace Sy11a.Gate;

// One tool load's answer (#1369 S4-2a, ToolLoadRun.RunAsync): exactly one
// of the two is set. `Process` is the child that ran (the caller judges its
// exit code and output); `SandboxRefusal` is the raw text of a load the
// sandbox refused to run or that did not start under its plan, never
// retried and never answered on the host, which the caller maps to its own
// id.
public sealed record ToolLoadResult(BuildProcessResult? Process, string? SandboxRefusal);
