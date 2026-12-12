namespace Sy11a.Test.Cli;

// What the run produced: the project runs in the plan's order and the wall
// time of the whole run. The wall time rides on the outcome for the report
// that shows it (the report slice of #1077); the run hands it over here.
internal sealed record TestRunOutcome(IReadOnlyList<ProjectRun> Runs, TimeSpan WallTime);
