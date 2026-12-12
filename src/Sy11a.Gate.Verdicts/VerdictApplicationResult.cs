namespace Sy11a.Gate.Verdicts;

// The result of `VerdictApplication.Apply`: the items the matcher
// accepted, the items it could not cover (with their symbol keys, when
// the matcher's `keyOf` produced one), and the verdict-check results
// whose state is not `Valid` (i.e. the entries that expired against
// the head compilations). All three lists preserve the iteration order
// of the inputs (`Accepted` / `StillFailing` track `failing` order;
// `Expired` tracks `results` order) so the report keeps its
// file-order guarantee.
public sealed record VerdictApplicationResult<T>(
    IReadOnlyList<AcceptedItem<T>> Accepted,
    IReadOnlyList<FailingItem<T>> StillFailing,
    IReadOnlyList<VerdictCheckResult> Expired);
