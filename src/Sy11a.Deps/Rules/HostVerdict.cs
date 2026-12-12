namespace Sy11a.Deps.Rules;

// The whole answer of the host comparison (case 0011 R-060): the
// findings in the input order of the components, the components not
// compared and why, and the channels the catalog did not carry,
// distinct. A record, because the verdict is data with value
// equality.
internal sealed record HostVerdict(
    IReadOnlyList<HostFinding> Findings,
    IReadOnlyList<string> NotChecked,
    IReadOnlyList<string> MissingChannels);
