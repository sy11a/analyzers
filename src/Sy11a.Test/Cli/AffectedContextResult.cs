using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// The shared shape of `CommonSteps.PrepareAffectedContextAsync` (case 0002
// M4, T42). The method returns a result with two arms: a successful
// preparation (the context) or a typed failure (the kind of probe that
// failed, plus the exception or the `BuildResult` and the test-change
// findings the caller needs to surface). `check` maps each failure to the
// original report writers (a SARIF report, a labelled tool problem,
// `sarif: <path>`); `mutate` maps each to a labelled stderr line and
// exit 2. The kinds follow the order of the probes in `check --affected`
// (R-073, R-080).
//
// A third arm (#1368 C3): the empty change set, asked for by `check` only.
// The change set holds no changed file, so no restore and no graph read
// ran; the arm carries the change set and its test-change analysis, and
// writes the nothing-affected report the full path writes for them.
internal sealed record AffectedContextResult(
    AffectedContext? Context,
    AffectedContextFailure? Failure)
{
    private ChangeSet? ShortCircuitChangeSet { get; init; }

    private TestChangeAnalysis? ShortCircuitTestChanges { get; init; }

    // Whether this is the empty change set arm (#1368 C3): no context, no
    // failure, the nothing-affected report to write. Only a caller that
    // asked for the short-circuit (`check`) gets it.
    public bool IsEmptyChangeSet => ShortCircuitChangeSet is not null;

    public static AffectedContextResult Ok(AffectedContext context) => new(context, Failure: null);

    public static AffectedContextResult Fail(AffectedContextFailure failure) => new(Context: null, failure);

    public static AffectedContextResult Empty(ChangeSet changeSet, TestChangeAnalysis testChanges)
    {
        ArgumentNullException.ThrowIfNull(changeSet);
        ArgumentNullException.ThrowIfNull(testChanges);
        return new AffectedContextResult(Context: null, Failure: null) { ShortCircuitChangeSet = changeSet, ShortCircuitTestChanges = testChanges };
    }

    // On the empty change set arm, writes the nothing-affected report (the
    // one ResolveSelectionForAffectedAsync writes for a Nothing selection,
    // with the short-circuit's opt-in phase line) and returns its exit
    // code; on the other arms, writes nothing and returns null.
    public int? WriteEmptyChangeSetReport(string outputFullPath, string repositoryRoot)
    {
        if (ShortCircuitChangeSet is not { } changeSet || ShortCircuitTestChanges is not { } testChanges)
        {
            return null;
        }

        return EmptyChangeSet.Report(
            () => CheckReportWriter.WriteNothingAffectedReport(changeSet, testChanges.ToFindings(), outputFullPath, repositoryRoot));
    }
}
