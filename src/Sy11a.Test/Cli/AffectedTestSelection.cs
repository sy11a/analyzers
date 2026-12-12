using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The affected selection narrowed to runnable test projects: which projects run,
// how they are reported in Run, why the run is full (if it is), and whether each
// selected test project is built separately or through one solution build.
//
// The policy-only narrowing of #1126 narrows this selection and does not replace
// it: the narrowed selection keeps today's full reason (the run is still full
// for today's reason) and today's build targets (the build is today's
// selection - the build is the real check for a policy-only change).
//
// The declared-read widening of #1233 widens this selection and does not replace
// it either: a test project that declares a read of a changed file joins the
// selection with a reason text of its own, and the build targets grow with it
// (the added project is compiled before it runs).
internal sealed record AffectedTestSelection(
    List<TestProject> TestProjects,
    IReadOnlyList<RunProject> SelectedRunProjects,
    string? FullReason,
    List<string>? PerProjectBuildTargets)
{
    // The report line of the policy-only narrowing (#1126): "policy-only
    // change: N projects instead of M". N is the narrowed count (today's
    // selection narrowed to the owners of the changed policy paths), M
    // today's count. The line rides along with the selection it names, so
    // the report that writes the selection writes the line too. Null for
    // every selection that is not a policy-only narrowing: such a run's
    // report line is today's line.
    //
    // The analyzer-edge narrowing of #1196 appends its lines here too, after
    // the policy-only line when both apply: one "analyzer-edge only: ..."
    // line per dropped project (`AnalyzerEdgeSelection`), so the report
    // carries them without a second rider.
    public string? PolicyOnlyNote { get; init; }
}
