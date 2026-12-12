namespace Sy11a.Deps.Rules;

// One channel of the release metadata (case 0011 R-060): the channel
// version (`10.0`), the end-of-support date SYV0021 reads — and the
// advisory signal's, when it sits within 90 days (plan ruling
// "End-of-support advisories") — and the channel's releases in the
// document's order. A record, because the channel is data with value
// equality.
internal sealed record HostChannel(string Channel, DateOnly? EndOfSupport, IReadOnlyList<HostRelease> Releases);
