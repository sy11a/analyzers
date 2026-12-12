namespace Sy11a.Deps.Mirror;

// One channel of the catalog (case 0011 R-060): the channel version,
// the end-of-support date — SYV0021's clock, and the advisory
// signal's when it sits within 90 days (plan ruling "End-of-support
// advisories") — and the channel's releases in the document's order.
// A record, because the channel is data with value equality.
internal sealed record ChannelReleases(string Channel, DateOnly? EndOfSupport, IReadOnlyList<ReleaseEntry> Releases);
