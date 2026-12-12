using Sy11a.Gate;

namespace Sy11a.Lint.Check;

// The outcome of the decision-0009 pre-build stage (BuildSandboxStage.PrepareAsync):
// the request (stamped with the sandbox line and the read-only binds when the
// decision had no problem), the sandbox the builds run under (null = unsandboxed),
// the `sandbox:` report line, and the fail-closed problem when the decision, the
// restore or the post-restore closure check stopped the run before any build
// (the caller returns BuildSandboxStage.FailureReport for it).
internal sealed record SandboxPreparation(BuildRequest Request, BuildSandbox? Sandbox, string Line, ToolProblem? Problem);
