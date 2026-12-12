namespace Sy11a.Deps.Mirror;

// The release metadata the host rules read (case 0011 slice 1.3): the
// channels that were asked for, the CVE ids the KEV feed pins a
// deadline to, and the problems the read met. The rules read on only
// when `Problems` is empty — the catalog never hides a channel it
// could not read behind a partial answer (R-022 fails closed).
internal sealed record ReleaseCatalog
{
    // The copies are the point: the dictionary and the set become
    // ordinal whatever the caller passed — a channel key or a CVE id
    // held with another comparer must not answer a lookup the rules
    // make ordinally — and the freeze runs both ways, so a collection
    // the caller keeps cannot change under the rules that read the
    // catalog.
    public ReleaseCatalog(
        IReadOnlyDictionary<string, ChannelReleases> channels,
        IReadOnlySet<string> kevCves,
        IReadOnlyList<string> problems)
    {
        Channels = new Dictionary<string, ChannelReleases>(channels, StringComparer.Ordinal);
        KevCves = new HashSet<string>(kevCves, StringComparer.Ordinal);
        Problems = [.. problems];
    }

    // The channels that were asked for, keyed by channel version
    // (`10.0`), ordinal; a channel the read could not finish is absent,
    // its problem in `Problems`.
    public IReadOnlyDictionary<string, ChannelReleases> Channels { get; }

    // The CVE ids of the CISA KEV feed, ordinal: the ids are ASCII,
    // and a match that ignored case would let one spelling answer
    // another.
    public IReadOnlySet<string> KevCves { get; }

    // Every problem the read met, in read order; empty when the
    // catalog is whole.
    public IReadOnlyList<string> Problems { get; }
}
