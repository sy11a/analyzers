using System.Diagnostics.CodeAnalysis;

namespace Sy11a.Arch.Cli;

// The outcome of one advisory jscpd invocation: the Type 3 clone list
// `ClonePass.EmitAdvisory` returns, or a `FailureMessage` (the hint
// jscpd itself surfaces). The `--affected` mode runs the advisory
// invocation alongside the gate run (`JscpdPass.RunAffectedAsync`);
// `pack --diff` runs the advisory invocation alone
// (`JscpdPass.RunAdvisoryAsync`, case 0005 P4 R-004) so the gate run is
// not paid for. `FailureMessage` is set only by `Fail`; `Succeeded`
// is annotated so callers reading it after `!Succeeded` need no `??` or
// `!` to dereference `FailureMessage`.
internal sealed record JscpdAdvisoryResult(
    [property: MemberNotNullWhen(false, "FailureMessage")] bool Succeeded,
    IReadOnlyList<CloneRow> AdvisoryClones,
    string? FailureMessage)
{
    public static JscpdAdvisoryResult Ok(IReadOnlyList<CloneRow> advisory)
        => new(Succeeded: true, AdvisoryClones: advisory, FailureMessage: null);

    public static JscpdAdvisoryResult Fail(string failureMessage)
        => new(Succeeded: false, AdvisoryClones: Array.Empty<CloneRow>(), FailureMessage: failureMessage);
}
