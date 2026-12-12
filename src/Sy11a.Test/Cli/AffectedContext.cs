using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// The shape of an affected-context preparation (case 0002 M4, T42). The
// shared `CommonSteps.PrepareAffectedContextAsync` returns this when
// every probe and every step (graph target resolve, targets, git,
// test-change, restore, graph) succeeded. `check` and `mutate` only
// need the change set, the test-change analysis and the graph from this
// record; the graph target and targets path are kept so the caller's
// preflight (and `check`'s report) can reach them without re-running
// the probes.
internal sealed record AffectedContext(
    string GraphTarget,
    string TargetsPath,
    ChangeSet ChangeSet,
    TestChangeAnalysis TestChanges,
    ProjectGraph Graph);
