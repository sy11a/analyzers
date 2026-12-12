using Sy11a.Gate;

namespace Sy11a.Opsec.Cli;

// The validation of the check's own options (case 0013 R-002): a gate error, exit 2 with a
// report, never a parser default.
internal static class CheckOptionValidation
{
    internal const string UsageProblemId = "SYO-USAGE";

    // Exactly one mode must be named: neither is no mode, both is two. Everything else the
    // parser itself refuses before the action runs (Program's parse-error path).
    internal static ToolProblem? Validate(bool staged, bool full)
    {
        return staged == full
            ? new ToolProblem(
                UsageProblemId,
                "exactly one of --staged and --full must be named: the run scans either the staged paths or every index entry")
            : null;
    }
}
