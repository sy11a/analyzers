using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// The kind of a failed `CommonSteps.PrepareAffectedContextAsync`, with
// the data the caller needs to write the failure message and the SARIF
// report. `TestChanges` and `Git` carry the same `AffectedException` and
// are reported separately only so `check` can label them as `SY-GIT`
// (R-073 keeps the test-change findings together with the SARIF report).
// `Restore` carries the `BuildResult` (exit code, output tail), the
// test-change findings the report lists whether or not the run reaches
// the tests (R-073), and the change set the SARIF report records for
// the affected mode. `Graph` carries the change set too: the report
// records it in `CheckRunInfo` the same way `Restore` does.
// `TargetsFile` is a pre-flight failure with no exception or build
// data; the helper has already written the labelled stderr line, so
// the caller just exits 2 and `check` skips the SARIF (no change set,
// no findings). `GraphResolve` is the graph-target resolve failure
// (#219); it is also a pre-flight failure but carries the
// `AffectedException` from `ResolveGraphTarget`, so `check` writes
// the SY-GRAPH SARIF and `mutate` writes the SY-GRAPH stderr line.
// `RestoreFailureMessage` formats the
// `BuildResult` into the `SY-BUILD` labelled line `mutate` writes to
// stderr, so the caller can read the formatted message without
// referencing `BuildResult` itself. `WriteStderrLineAndExitAsync` is
// `mutate`'s end of the pipeline-failure mapping: each kind produces
// the labelled stderr line `mutate` writes and returns the exit code
// 2; the pre-flight kinds exit 2 with no further output because the
// shared helper has already written the labelled line. `Sandbox`
// (#1369 S4-1b) carries the restore sandbox's refusal
// (`SandboxRefusal`, already prefixed with ToolRestoreRun.RefusalPrefix,
// TestRestoreOutcome), the change set and the R-073 findings: `mutate`
// writes the SYT-PREFLIGHT line, `check` the SYT-PREFLIGHT report, both
// exit 2.
internal sealed record AffectedContextFailure(
    AffectedContextFailureKind Kind,
    AffectedException? Exception,
    BuildResult? RestoreResult,
    ChangeSet? ChangeSet,
    IReadOnlyList<Finding>? TestChangeFindings)
{
    public string? SandboxRefusal { get; private init; }

    public static AffectedContextFailure TargetsFile() =>
        new(AffectedContextFailureKind.TargetsFile, Exception: null, RestoreResult: null, ChangeSet: null, TestChangeFindings: null);

    public static AffectedContextFailure GraphResolve(AffectedException ex) =>
        new(AffectedContextFailureKind.GraphResolve, ex, RestoreResult: null, ChangeSet: null, TestChangeFindings: null);

    public static AffectedContextFailure Git(AffectedException ex) =>
        new(AffectedContextFailureKind.Git, ex, RestoreResult: null, ChangeSet: null, TestChangeFindings: null);

    public static AffectedContextFailure TestChanges(AffectedException ex, ChangeSet changeSet) =>
        new(AffectedContextFailureKind.TestChanges, ex, RestoreResult: null, changeSet, TestChangeFindings: null);

    public static AffectedContextFailure Restore(BuildResult result, ChangeSet? changeSet, IReadOnlyList<Finding>? findings) =>
        new(AffectedContextFailureKind.Restore, Exception: null, result, changeSet, findings);

    public static AffectedContextFailure Graph(AffectedException ex, ChangeSet? changeSet) =>
        new(AffectedContextFailureKind.Graph, ex, RestoreResult: null, changeSet, TestChangeFindings: null);

    public static AffectedContextFailure Sandbox(string refusal, ChangeSet? changeSet, IReadOnlyList<Finding>? findings) =>
        new(AffectedContextFailureKind.Sandbox, Exception: null, RestoreResult: null, changeSet, findings) { SandboxRefusal = refusal };

    // The failure of a restore that did not pass (TestRestore): a refusal
    // is `Sandbox`, a restore that ran and failed is `Restore`.
    public static AffectedContextFailure OfRestore(TestRestoreOutcome outcome, ChangeSet? changeSet, IReadOnlyList<Finding>? findings)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return outcome.SandboxRefusal is { } refusal
            ? Sandbox(refusal, changeSet, findings)
            : Restore(outcome.Failed!, changeSet, findings);
    }

    public string RestoreFailureMessage()
    {
        BuildResult result = RestoreResult!;
        string exitCodeText = result.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $"the restore failed (exit {exitCodeText}). Output tail:{Environment.NewLine}{OutputTail.Tail(result.Output, 20)}";
    }

    public async Task<int> WriteStderrLineAndExitAsync()
    {
        switch (Kind)
        {
            case AffectedContextFailureKind.TargetsFile:
                {
                    return 2;
                }

            case AffectedContextFailureKind.GraphResolve:
            case AffectedContextFailureKind.Graph:
                {
                    // #1369 S4-2b: the graph read's sandbox refusal is
                    // SYT-PREFLIGHT, its failure SY-GRAPH (the id it carries).
                    await Console.Error.WriteLineAsync(
                        $"sy11a-test: {Exception!.RuleId}: {Exception.Message}",
                        CancellationToken.None)
                        .ConfigureAwait(false);
                    return 2;
                }

            case AffectedContextFailureKind.Git:
            case AffectedContextFailureKind.TestChanges:
                {
                    await Console.Error.WriteLineAsync(
                        $"sy11a-test: {Exception!.ProblemIdOr("SY-GIT")}: {Exception.Message}",
                        CancellationToken.None)
                        .ConfigureAwait(false);
                    return 2;
                }

            case AffectedContextFailureKind.Restore:
                {
                    await Console.Error.WriteLineAsync(
                        $"sy11a-test: SY-BUILD: {RestoreFailureMessage()}",
                        CancellationToken.None)
                        .ConfigureAwait(false);
                    return 2;
                }

            case AffectedContextFailureKind.Sandbox:
                {
                    await Console.Error.WriteLineAsync(
                        $"sy11a-test: SYT-PREFLIGHT: {SandboxRefusal}",
                        CancellationToken.None)
                        .ConfigureAwait(false);
                    return 2;
                }

            default:
                throw new InvalidOperationException(
                    $"unhandled AffectedContextFailureKind: {Kind}");
        }
    }
}
