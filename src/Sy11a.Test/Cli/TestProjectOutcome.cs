using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// What one project of the plan produced: the findings and the tool problems
// of that project alone (the run is parallel, so a project never writes into
// the shared lists — the merge happens after the pool has drained, in the
// plan's order) and the run it made (null when the project did not run: a
// skip, or a results directory that could not be reset).
internal sealed record TestProjectOutcome(
    ProjectRun? Run,
    List<Finding> Findings,
    List<ToolProblem> Problems);
