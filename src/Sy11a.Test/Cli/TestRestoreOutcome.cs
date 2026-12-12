using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// A restore that did not pass (TestRestore.RunAsync): exactly one of the two
// is set. `Failed` is a restore that ran and exited non-zero (SY-BUILD, "the
// restore failed"); `SandboxRefusal` is the message of a restore the sandbox
// refused to run, already prefixed with ToolRestoreRun.RefusalPrefix, which
// the caller reports as SYT-PREFLIGHT with exit 2.
internal sealed record TestRestoreOutcome(BuildResult? Failed, string? SandboxRefusal)
{
    public static TestRestoreOutcome Refused(string refusal) => new(Failed: null, ToolRestoreRun.RefusalPrefix + refusal);
}
