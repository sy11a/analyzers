using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The outcome of the selection step: the selection, the problems and the untested findings the run goes on with,
// or the exit code of the report it already wrote when nothing is runnable.
internal sealed record AffectedRunPlan(
    AffectedTestSelection Selected, List<ToolProblem> Problems, List<Finding> Untested, int? ReportedExitCode);
