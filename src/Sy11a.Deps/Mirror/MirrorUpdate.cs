using System.Globalization;
using Sy11a.Gate;

namespace Sy11a.Deps.Mirror;

// One whole `mirror update` run (case 0011 R-020): the release index
// first — without it the channel list is unknown, so nothing else is
// fetched — then every channel's releases.json as that index lists it,
// then the KEV feed, one source at a time into the store. Every source
// speaks for itself on one line: a success on stdout with the size and
// the SHA-256 the sidecar vouches for, a failure on stderr with the id
// and the reason. Exit 0 only when every source succeeded, 2 when any
// failed — R-022 fails closed, a mirror that is not complete is not
// fresh.
internal static class MirrorUpdate
{
    // The action of the mirror update: the body of the run, with the
    // writers the caller gives. The body lives here, so the helpers of
    // the run stay private to this class.
    //
    // The parse result is a type parameter: the mirror layer names no
    // command line type (architecture.yaml keeps System.CommandLine out
    // of it), and the command line layer names the one it parses with.
    // The mirror update reads nothing from the parse, so the type is
    // only what the action's shape carries.
    internal static Func<TParse, CancellationToken, Task<int>> Invocation<TParse>(
        MirrorOptions options, TimeProvider time, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        return Invocation<TParse>(options, time, () => output, () => error);
    }

    // The same action with the writers read when it runs (#1229): the
    // command line passes the console's, so a redirect of the console
    // before the run is the one it writes to. A writer that is not there
    // is a run that cannot report, so it fails closed with exit 2 before
    // anything is fetched.
    internal static Func<TParse, CancellationToken, Task<int>> Invocation<TParse>(
        MirrorOptions options, TimeProvider time, Func<TextWriter> outputWriter, Func<TextWriter> errorWriter)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(outputWriter);
        ArgumentNullException.ThrowIfNull(errorWriter);

        return async (_, cancellationToken) =>
        {
            if (outputWriter() is not { } output || errorWriter() is not { } error)
            {
                return CheckExitCodes.ToolFailure;
            }

            // The handler is created once and owned here: the downloader's
            // client does not dispose it (`disposeHandler: false`), so this
            // method is the one place it goes away, after the downloader.
            using HttpMessageHandler handler = options.HandlerFactory();
            MirrorStore store = new(options.Directory);
            using MirrorDownloader downloader = new(handler, store, time, options.DownloadTimeout);

            MirrorFetch index = await downloader
                .FetchAsync(MirrorSources.ReleaseIndex, cancellationToken)
                .ConfigureAwait(false);
            if (index is not MirrorFetch.Fetched indexFetched)
            {
                MirrorFetch.Failed indexFailure = (MirrorFetch.Failed)index;
                await error.WriteLineAsync(
                    FailureLine(MirrorSources.ReleaseIndex.Id, indexFailure.Reason),
                    CancellationToken.None).ConfigureAwait(false);
                return CheckExitCodes.ToolFailure;
            }

            // The index speaks first, in the same form as every source after it.
            await output.WriteLineAsync(
                SuccessLine(MirrorSources.ReleaseIndex.Id, indexFetched.Sidecar),
                cancellationToken).ConfigureAwait(false);

            (IReadOnlyList<MirrorSource> sources, bool refused) = await ChannelSourcesAsync(store, indexFetched.Sidecar, error)
                .ConfigureAwait(false);
            bool all = !refused;
            foreach (MirrorSource source in sources)
            {
                all &= await FetchOneAsync(downloader, source, output, error, cancellationToken).ConfigureAwait(false);
            }

            all &= await FetchOneAsync(downloader, MirrorSources.Kev, output, error, cancellationToken).ConfigureAwait(false);
            return all ? CheckExitCodes.Clean : CheckExitCodes.ToolFailure;
        };
    }

    // The channel sources the just-fetched index lists, read back bound
    // through the store's `ReadDocument` (review 1.2-r2, item N2): the
    // bytes are read once, the store vouches for them, and the sidecar of
    // that read must carry the very SHA-256 this run fetched and printed —
    // so the channels are never listed from bytes the run did not vouch
    // for. A verdict that is not `Present` or a hash that differs is the
    // same failure: no channel is fetched, the KEV feed still is, and the
    // run exits 2. The reason is local text that may quote the disk's own
    // IO message, so it goes through `ShownText` like every other reason
    // on a stderr line of this command (review 1.2-r2, item N7).
    private static async Task<(IReadOnlyList<MirrorSource> Sources, bool Refused)> ChannelSourcesAsync(
        MirrorStore store,
        MirrorSidecar indexSidecar,
        TextWriter error)
    {
        using MirrorDocument index = store.ReadDocument(MirrorSources.ReleaseIndex);
        if (index.Read is not MirrorRead.Present present
            || index.Document is not { } document
            || !string.Equals(present.Sidecar.Sha256, indexSidecar.Sha256, StringComparison.Ordinal))
        {
            await error.WriteLineAsync(
                FailureLine(MirrorSources.ReleaseIndex.Id, $"unreadable: {ShownText.Of(IndexReason(index, indexSidecar))}"),
                CancellationToken.None).ConfigureAwait(false);
            return ([], Refused: true);
        }

        IReadOnlyList<(string Channel, string Url)>? channels = MirrorSources.ListedChannels(document);
        if (channels is null)
        {
            await error.WriteLineAsync(
                FailureLine(MirrorSources.ReleaseIndex.Id, $"unreadable: no {MirrorSources.ReleaseIndex.RequiredArray} entries"),
                CancellationToken.None).ConfigureAwait(false);
            return ([], Refused: true);
        }

        return await ListedSourcesAsync(channels, error).ConfigureAwait(false);
    }

    // Why a committed index may not list its channels: a verdict that is
    // not `Present` carries its own reason, and a `Present` pair whose
    // SHA-256 is not the one this run printed holds bytes that changed
    // under the run between the commit and the read.
    private static string IndexReason(MirrorDocument index, MirrorSidecar fetched)
    {
        if (index.Read is MirrorRead.Unreadable unreadable)
        {
            return unreadable.Reason;
        }

        if (index.Read is MirrorRead.Missing)
        {
            return "the mirror files are missing";
        }

        if (index.Read is MirrorRead.Present present
            && !string.Equals(present.Sidecar.Sha256, fetched.Sha256, StringComparison.Ordinal))
        {
            return "the bytes on disk are not the bytes the sidecar vouches for";
        }

        return "unknown state";
    }

    // The listed channels as sources. An entry the index names but
    // `Channel` refuses is a failure of the index itself — one stderr
    // line like any other, counted as failed — while the entries that do
    // map still run. The channel and the url are the index's own text,
    // downloaded data, so they go through `ShownText` before the line
    // (review 1.2-r1, item 7).
    private static async Task<(IReadOnlyList<MirrorSource> Sources, bool Refused)> ListedSourcesAsync(
        IReadOnlyList<(string Channel, string Url)> channels, TextWriter error)
    {
        List<MirrorSource> sources = [];
        bool refused = false;
        foreach ((string channel, string url) in channels)
        {
            MirrorSource? source = MirrorSources.Channel(channel, url);
            if (source is null)
            {
                await error.WriteLineAsync(
                    FailureLine(MirrorSources.ReleaseIndex.Id, $"channel entry refused: {ShownText.Of(channel)} {ShownText.Of(url)}"),
                    CancellationToken.None).ConfigureAwait(false);
                refused = true;
                continue;
            }

            sources.Add(source);
        }

        return (sources, refused);
    }

    // One source fetched and reported: its size and SHA-256 on stdout when
    // the store holds the new copy, the id and the reason on stderr when
    // it does not. The answer is whether the source succeeded.
    private static async Task<bool> FetchOneAsync(
        MirrorDownloader downloader, MirrorSource source, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        MirrorFetch fetch = await downloader.FetchAsync(source, cancellationToken).ConfigureAwait(false);
        if (fetch is not MirrorFetch.Fetched fetched)
        {
            MirrorFetch.Failed failed = (MirrorFetch.Failed)fetch;
            await error.WriteLineAsync(
                FailureLine(source.Id, failed.Reason),
                CancellationToken.None).ConfigureAwait(false);
            return false;
        }

        await output.WriteLineAsync(
            SuccessLine(source.Id, fetched.Sidecar),
            cancellationToken).ConfigureAwait(false);
        return true;
    }

    // The failure line of a source: the command's own prefix, the id
    // of the source and the reason, in the one form every stderr line
    // of the run takes.
    private static string FailureLine(string sourceId, string reason)
        => $"sy11a-deps: {MirrorErrors.Mirror}: {sourceId}: {reason}";

    // The success line of a source: the id, the size and the SHA-256
    // the sidecar vouches for, in the one form every stdout line of
    // the run takes.
    private static string SuccessLine(string sourceId, MirrorSidecar sidecar)
        => string.Create(CultureInfo.InvariantCulture, $"{sourceId} {sidecar.Size} bytes sha256 {sidecar.Sha256}");
}
