namespace Sy11a.Deps.Mirror;

// What one `mirror update` run works with (case 0011 slice 1.2): the
// directory the store keeps and the handler the downloads go through. The
// command line has no option for either — the URLs are fixed in the code
// and the cache is the user's (plan ruling "Downloads") — so this record
// is the test seam: tests pass a temp directory and a stub handler.
internal sealed record MirrorOptions(string Directory, Func<HttpMessageHandler> HandlerFactory)
{
    // The deadline of one download, one source, headers and body (plan
    // ruling "Downloads"): the default is what a real run allows, and a
    // test passes milliseconds to pin a stalled body.
    public TimeSpan DownloadTimeout { get; init; } = TimeSpan.FromMinutes(2);

    // What a real run uses: the user's cache directory and the sockets
    // handler the downloader dictates.
    public static MirrorOptions Default() => new(MirrorStore.DefaultDirectory(), static () => MirrorDownloader.CreateDefaultHandler());
}
