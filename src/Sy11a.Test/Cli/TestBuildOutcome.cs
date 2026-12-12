namespace Sy11a.Test.Cli;

// One build step (TestBuild.BuildAsync, #1369 S4-2b): exactly one of the two
// is set. `Result` is the build that ran (exit 0 or not; a non-zero exit is
// SY-BUILD); `SandboxRefusal` is the message of a build the sandbox refused
// to run, or whose output the host refused to copy back, already prefixed
// with TestSandboxStep.RefusalPrefix, which the caller reports as
// SYT-PREFLIGHT with exit 2, never retried and never answered on the host.
internal sealed record TestBuildOutcome(BuildResult? Result, string? SandboxRefusal);
