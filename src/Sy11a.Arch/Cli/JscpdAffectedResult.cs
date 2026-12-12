using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The outcome of the affected-mode jscpd run: `MainReport` (the
// `--baseline-from-ref` gate run), the SYA1201 findings already
// filtered to clones that touch changed lines, and the Type 3
// advisory list. The advisory JSON itself is not kept: the gate
// consumes only the findings and the clones, so the run that
// populated the result discards the advisory JSON. On failure
// `FailureMessage` carries the installer's error hint.
internal sealed record JscpdAffectedResult(
    bool Succeeded,
    JscpdReport? MainReport,
    IReadOnlyList<Finding> Sya1201Findings,
    IReadOnlyList<CloneRow> AdvisoryClones,
    string? FailureMessage)
{
    public static JscpdAffectedResult Ok(
        JscpdReport mainReport,
        IReadOnlyList<Finding> sya1201,
        IReadOnlyList<CloneRow> advisory)
    {
        return new(
            Succeeded: true,
            MainReport: mainReport,
            Sya1201Findings: sya1201,
            AdvisoryClones: advisory,
            FailureMessage: null);
    }

    public static JscpdAffectedResult Fail(string failureMessage)
    {
        return new(
            Succeeded: false,
            MainReport: null,
            Sya1201Findings: Array.Empty<Finding>(),
            AdvisoryClones: Array.Empty<CloneRow>(),
            FailureMessage: failureMessage);
    }
}

