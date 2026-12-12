namespace Sy11a.Gate;

// One tool restore's answer (#1369 S4-1a): exactly one of the two is set.
// `Process` is the restore that ran (the caller judges its exit code and
// output); `SandboxRefusal` is the raw text of a restore the sandbox
// refused to run, never retried and never answered by a restore on the
// host, which the caller prefixes with ToolRestoreRun.RefusalPrefix and
// maps to its own id.
public sealed record ToolRestoreResult(BuildProcessResult? Process, string? SandboxRefusal);
