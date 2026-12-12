using System.Globalization;
using System.Text.Json;
using Sy11a.Gate;

namespace Sy11a.Deps.Mirror;

// The network half of the mirror (case 0011 R-020, plan ruling
// "Downloads"): it downloads one source into the store, or says why it did
// not. Everything a download can meet on the way — a redirect the plan does
// not allow, a status that is not a success, a body over the cap, a
// document that is not JSON, the network's or the disk's own failure, a
// body that outlives its deadline — is `Failed` with the reason, never an
// exception for the caller to catch; only the caller's own cancellation
// escapes. Every failure path discards the temp file, and the published
// pair fails closed: either the previous pair as it was, or — when the
// commit's second rename fails — a pair that reads unreadable until the
// next update. Only a complete download reaches `Commit`.
internal sealed class MirrorDownloader(
    HttpMessageHandler handler, MirrorStore store, TimeProvider time, TimeSpan timeout) : IDisposable
{
    // At most three redirects followed (plan ruling "Downloads"); the
    // fourth target is refused like any other the rules below reject.
    private const int MaxRedirects = 3;

    private readonly HttpClient _client = new(handler, disposeHandler: false)
    {
        // The client has no timeout of its own: the deadline of one whole
        // download, headers to body, is the linked token `DownloadAsync`
        // builds from this timeout (plan ruling "Downloads"), so a body
        // that trickles or stalls cannot outlive it.
        Timeout = Timeout.InfiniteTimeSpan,
    };

    // The handler production code passes to the constructor. Redirects are
    // decided here in this class, one hop at a time under the plan's rules,
    // never by the handler in a batch the code cannot check.
    public static HttpMessageHandler CreateDefaultHandler() => new SocketsHttpHandler { AllowAutoRedirect = false };

    public void Dispose() => _client.Dispose();

    // One source, downloaded whole or not at all. An
    // `OperationCanceledException` while the caller's token is NOT
    // cancelled is the download's deadline — the same failure as a refused
    // connection, not a cancellation. An exception's message is the
    // network's or the disk's own text, so it goes through `ShownText`
    // before it becomes the reason (review 1.2-r1, item 7).
    public async Task<MirrorFetch> FetchAsync(MirrorSource source, CancellationToken cancellationToken)
    {
        try
        {
            return await DownloadAsync(source, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new MirrorFetch.Failed(string.Create(
                CultureInfo.InvariantCulture, $"timed out after {timeout.TotalSeconds} seconds"));
        }
        // The network's and the disk's own failures, one wrap for all
        // three: each is `Failed` with the message, none an exception for
        // the caller to catch.
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            return new MirrorFetch.Failed(ShownText.Of(ex.Message));
        }
    }

    // The whole download against one temp file, under one deadline: the
    // linked token carries the caller's cancellation and, after the
    // timeout, this method's own, so the headers and every read and write
    // of the body share one budget. Whatever the outcome, a download that
    // did not commit has its temp file taken back, and only `Commit` ever
    // touches the published pair.
    private async Task<MirrorFetch> DownloadAsync(MirrorSource source, CancellationToken cancellationToken)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);

        string tempPath = store.CreateTempFile();
        try
        {
            MirrorFetch outcome = await WriteAsync(source, tempPath, deadline.Token).ConfigureAwait(false);
            if (outcome is not MirrorFetch.Fetched)
            {
                store.Discard(tempPath);
            }

            return outcome;
        }
        catch
        {
            store.Discard(tempPath);
            throw;
        }
    }

    // From the first request to the committed pair: the response (redirects
    // and status decided), the body (capped), the document (parsed, its
    // shape checked), then the sidecar and the swap.
    private async Task<MirrorFetch> WriteAsync(MirrorSource source, string tempPath, CancellationToken cancellationToken)
    {
        (HttpResponseMessage? response, string? reason) = await GetResponseAsync(source, cancellationToken)
            .ConfigureAwait(false);
        if (response is null)
        {
            return new MirrorFetch.Failed(reason!);
        }

        using (response)
        {
            return await StoreAsync(source, response, tempPath, cancellationToken).ConfigureAwait(false);
        }
    }

    // The request, hop by hop: a 3xx is followed only to an https target
    // on the same host (ordinal ignore case) on the default port with no
    // user info — a relative `Location` resolves against the URI it was
    // answered for — and at most three times; anything else, a 3xx without
    // a `Location`, and a final status that is not a success, is a failure
    // with the reason.
    private async Task<(HttpResponseMessage? Response, string? Reason)> GetResponseAsync(
        MirrorSource source, CancellationToken cancellationToken)
    {
        Uri current = source.Uri;
        for (int redirects = 0; ; redirects++)
        {
            HttpResponseMessage response = await _client
                .GetAsync(current, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if ((int)response.StatusCode is not (>= 300 and < 400))
            {
                if (response.IsSuccessStatusCode)
                {
                    return (response, null);
                }

                string answered = string.Create(
                    CultureInfo.InvariantCulture, $"the server answered {(int)response.StatusCode} {response.StatusCode}");
                response.Dispose();
                return (null, answered);
            }

            Uri? location = response.Headers.Location;
            int code = (int)response.StatusCode;
            response.Dispose();

            if (location is null)
            {
                return (null, string.Create(CultureInfo.InvariantCulture, $"a {code} redirect without Location"));
            }

            Uri? next = RedirectTarget(source, current, location);
            if (redirects >= MaxRedirects || next is null)
            {
                // The target is the server's own text, so it is shown
                // through `ShownText` (review 1.2-r1, item 7).
                return (null, $"redirect to {ShownText.Of(location.ToString())} refused");
            }

            current = next;
        }
    }

    // A redirect target the plan allows following, or null: https, no user
    // info, the default port, the same host as the source itself. The
    // source's host is the anchor for every hop — a redirect planted in
    // downloaded data goes nowhere else.
    private static Uri? RedirectTarget(MirrorSource source, Uri current, Uri location)
    {
        Uri target = location.IsAbsoluteUri ? location : new Uri(current, location);
        bool allowed = string.Equals(target.Scheme, "https", StringComparison.Ordinal)
            && target.IsDefaultPort
            && target.UserInfo.Length is 0
            && string.Equals(target.Host, source.Uri.Host, StringComparison.OrdinalIgnoreCase);
        return allowed ? target : null;
    }

    // The body into the temp file, then the sidecar and the swap. The size
    // cap is checked twice: against `Content-Length` before a byte is read,
    // and against the count while the body streams, because the header is
    // the server's word and the count is the bytes.
    private async Task<MirrorFetch> StoreAsync(
        MirrorSource source, HttpResponseMessage response, string tempPath, CancellationToken cancellationToken)
    {
        long? declared = response.Content.Headers.ContentLength;
        if (declared is > MirrorSources.MaxBytes)
        {
            return new MirrorFetch.Failed(string.Create(
                CultureInfo.InvariantCulture,
                $"the download declares {declared} bytes, above the cap of {MirrorSources.MaxBytes} bytes"));
        }

        long? size = await CopyCappedAsync(response, tempPath, cancellationToken).ConfigureAwait(false);
        if (size is null)
        {
            return new MirrorFetch.Failed($"the download passed the cap of {MirrorSources.MaxBytes} bytes");
        }

        string? jsonFailure = JsonFailure(source, tempPath);
        if (jsonFailure is not null)
        {
            return new MirrorFetch.Failed(jsonFailure);
        }

        MirrorSidecar sidecar = SidecarOf(source, tempPath, size.Value);
        store.Commit(source, tempPath, sidecar);
        return new MirrorFetch.Fetched(sidecar);
    }

    // The body into the temp file, counting bytes; the count when it ended
    // within the cap, null the moment it passes it — the rest of the body
    // is not read, the file is the caller's to discard.
    private static async Task<long?> CopyCappedAsync(
        HttpResponseMessage response, string tempPath, CancellationToken cancellationToken)
    {
        Stream body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (body.ConfigureAwait(false))
        {
            FileStream temp = File.Open(tempPath, FileMode.Open, FileAccess.Write, FileShare.None);
            await using (temp.ConfigureAwait(false))
            {
                byte[] buffer = new byte[64 * 1024];
                long total = 0;
                while (true)
                {
                    int read = await body.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                    if (read is 0)
                    {
                        return total;
                    }

                    total += read;
                    if (total > MirrorSources.MaxBytes)
                    {
                        return null;
                    }

                    await temp.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    // The downloaded document as JSON, under the mirror's depth limit, read
    // only after the size cap held, and judged by the source's own shape —
    // an object holding its required array, not empty — before `Commit`,
    // so a 200 that is JSON but not one of our documents never replaces
    // the previous copy (review 1.2-r1, item 6). Null when the bytes are
    // data the gate can read; the reason when they are not.
    private static string? JsonFailure(MirrorSource source, string tempPath)
    {
        try
        {
            using FileStream data = File.Open(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using JsonDocument document = JsonDocument.Parse(
                data, new JsonDocumentOptions { MaxDepth = MirrorSources.MaxJsonDepth });

            return MirrorSource.ShapeFailure(source, document.RootElement);
        }
        catch (JsonException ex)
        {
            return $"not valid JSON: {ShownText.Of(ex.Message)}";
        }
    }

    // The sidecar of the temp file: the URL the source names, the clock the
    // run injected, the counted size and the SHA-256 of the bytes on disk.
    private MirrorSidecar SidecarOf(MirrorSource source, string tempPath, long size)
    {
        using FileStream data = File.OpenRead(tempPath);
        return new MirrorSidecar(source.Uri, time.GetUtcNow(), size, MirrorSidecar.Sha256Of(data));
    }
}
