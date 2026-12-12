using System.Text.Json;
using Sy11a.Gate;

namespace Sy11a.Deps.Mirror;

// The one walk over the sources of a mirror (case 0011 R-022, R-063):
// the release index first — read bound (review 1.2-r2, item N2), so
// the channels are listed from the very document the store vouched
// for, never from a second read of the file a concurrent update could
// have swapped bytes into — then every channel the index lists that
// `MirrorSources.Channel` accepts, in the index's order, and the KEV
// feed last. The freshness check (R-022) and the scan's document
// (R-063) walk this one walk: one judges each source it visits, the
// other answers it as data. An entry the index names but `Channel`
// refuses is not a source: the walk says so to the problem listener —
// the freshness check reports it in the index's own name, and the
// scan's document, written after that check passed, leaves it out.
internal static class MirrorWalk
{
    // Every source of the mirror in read order, one `visit` per source
    // with how it read. `problem`, when a listener is given, hears the
    // index's own anomalies: a present index that lists no channels,
    // and a channel entry the catalogue refuses. The index document
    // is disposed before the KEV feed is read, exactly as the
    // freshness check always walked it.
    public static void Sources(MirrorStore store, Action<MirrorSource, MirrorRead> visit, Action<string>? problem = null)
    {
        using (MirrorDocument index = store.ReadDocument(MirrorSources.ReleaseIndex))
        {
            visit(MirrorSources.ReleaseIndex, index.Read);
            if (index.Read is MirrorRead.Present && index.Document is { } document)
            {
                Channels(store, document, visit, problem);
            }
        }

        visit(MirrorSources.Kev, store.Read(MirrorSources.Kev));
    }

    // The channels of a present index: an entry the index names but
    // `MirrorSources.Channel` refuses is a problem of the index
    // itself, in the index's name; an accepted channel is a source of
    // its own, read like any other. The channel and the url are the
    // index's own text, downloaded data, so they go through
    // `ShownText` (review 1.2-r1, item 7).
    private static void Channels(
        MirrorStore store,
        JsonDocument index,
        Action<MirrorSource, MirrorRead> visit,
        Action<string>? problem)
    {
        IReadOnlyList<(string Channel, string Url)>? channels = MirrorSources.ListedChannels(index);
        if (channels is null)
        {
            problem?.Invoke($"{MirrorSources.ReleaseIndex.Id}: unreadable: no {MirrorSources.ReleaseIndex.RequiredArray} entries");
            return;
        }

        foreach ((string channel, string url) in channels)
        {
            MirrorSource? source = MirrorSources.Channel(channel, url);
            if (source is null)
            {
                problem?.Invoke($"{MirrorSources.ReleaseIndex.Id}: channel entry refused: {ShownText.Of(channel)} {ShownText.Of(url)}");
                continue;
            }

            visit(source, store.Read(source));
        }
    }
}
