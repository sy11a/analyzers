using Microsoft.CodeAnalysis;

namespace Sy11a.Arch.Cli;

// `PackagesFolder` (#1369) is the run's packages folder the load's
// sandboxed restore wrote into (null: the host's own packages folder
// applies); the sandboxed load child read the same folder. Since #1369 S3
// it is per-run and deleted once the load returns (SolutionLoader), so it
// names where the packages were, not a folder to read again.
//
// `Evaluation` (#1369 S2b) answers the checks' MSBuild evaluation questions
// about the loaded projects and their ProjectReference closure from the load
// result the child recorded (RecordedProjectEvaluation); the parent
// evaluates no project file itself. A solution that was not loaded through
// SolutionLoader carries no evaluation: every question about a project
// throws ProjectEvaluationException (SY-LOAD at the call sites).
internal sealed record LoadedSolution(
    Solution Solution,
    IReadOnlyList<LoadedProject> Projects,
    string? PackagesFolder = null)
{
    public IProjectEvaluation Evaluation { get; init; } = RecordedProjectEvaluation.None;
}
