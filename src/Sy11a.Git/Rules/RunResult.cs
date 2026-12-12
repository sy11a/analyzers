using Sy11a.Gate;

namespace Sy11a.Git.Rules;

// What the run of the rules found: the findings, the advisory signals, the
// rules that could not be checked (with the reason) and the problem that
// ended the run, when one did (R-011).
internal sealed record RunResult(
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<AdvisorySignal> Advisory,
    IReadOnlyList<NotCheckedRule> NotChecked,
    ToolProblem? Problem);
