namespace Sy11a.Test.Cli;

// One project of the run plan (#1077): the project itself, the position it
// burns in the run (1-based) and the results directory it runs in. The
// position and the directory are facts of the plan — the plan is built
// before the first process starts — so the execution phase never computes a
// name.
//
// SkipReason is the reason the project does not run at all (null: it runs):
// a results directory that is not under the run root is a plan-time fact,
// and the reason is the tool problem the run reports for the project. A
// skipped project still burns its position, exactly as the sequential run
// did.
internal sealed record TestRunPlanItem(
    TestProject Project,
    int Position,
    string ResultsDirectory,
    string? SkipReason = null);
