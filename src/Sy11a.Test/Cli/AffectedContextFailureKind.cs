namespace Sy11a.Test.Cli;

// The kinds of failed `CommonSteps.PrepareAffectedContextAsync` (R-080,
// R-073). `TargetsFile` is a pre-flight failure (no change set, no
// findings): the helper has already written the labelled stderr line,
// so the caller just exits 2. `GraphResolve` is the graph-target
// resolve failure (#219), also a pre-flight failure with no change
// set, but it carries the `AffectedException` from
// `ResolveGraphTarget` so `check` can write the SY-GRAPH SARIF and
// `mutate` can write the SY-GRAPH stderr line. `Git` and
// `TestChanges` are reported with the same `SY-GIT` label; `Restore`
// carries the `BuildResult` and the R-073 findings; `Graph` carries
// the `AffectedException`. `Sandbox` is a restore the sandbox refused
// to run (#1369 S4-1b): SYT-PREFLIGHT, exit 2, with the change set and
// the R-073 findings in `check`'s report.
internal enum AffectedContextFailureKind
{
    TargetsFile,
    GraphResolve,
    Git,
    TestChanges,
    Restore,
    Graph,
    Sandbox,
}
