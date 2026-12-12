using System.Globalization;
using System.Security.Cryptography;

namespace Sy11a.Gate;

// Shared download + cache-root + SHA-256 helpers for the gate's external-tool
// installers (the sy11a-arch jscpd install in `JscpdInstaller` and the sy11a-test
// dotnet-stryker install in `StrykerInstaller`).
public sealed class ToolDownload : IToolDownload
{
    // The cache root the installers prepend under
    // ($XDG_CACHE_HOME/sy11a-arch and $XDG_CACHE_HOME/sy11a-test). `$XDG_CACHE_HOME`
    // when set and absolute wins; otherwise `~/.cache` (XDG Base Directory
    // Specification).
    //
    // #1094 (the #972 review's minor 1): the HOME fallback needs the SAME
    // rooted rule the XDG branch has. `HOME=relative` (and no rooted
    // XDG_CACHE_HOME) is a real host state: .NET's GetFolderPath(UserProfile)
    // returns the EMPTY STRING for a relative or non-existent HOME (and the
    // passwd home when HOME is unset), so the cache root would be empty or
    // relative and
    // every tool under it - the pinned jscpd binary, the pinned dotnet-stryker
    // tool - would be a bare-ish name the kernel's PATH search could resolve
    // to a program of the code under check (or a relative directory the run
    // would write into). The computation fails closed here: it refuses with
    // the typed answer below, and every caller maps that refusal to its own
    // failure answer - the arch tool's SY-JSCPD tool problem, the test tool's
    // install failure - never an unhandled crash.
    public static string CacheRoot()
    {
        string? xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (!string.IsNullOrWhiteSpace(xdg) && Path.IsPathFullyQualified(xdg))
        {
            return xdg;
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home) || !Path.IsPathFullyQualified(home))
        {
            throw new ToolCacheRootException(
                $"the cache root cannot be computed: the home directory '{home}' is not an absolute path; set XDG_CACHE_HOME to an absolute path (#1094)");
        }

        return Path.Combine(home, ".cache");
    }

    // The streaming HttpClient download shared by the jscpd tarball download and
    // the dotnet-stryker nupkg download. The body is streamed to the destination
    // file (no buffering of a full archive in memory); the try/finally around
    // `destination.DisposeAsync().ConfigureAwait(false)` is the only async dispose
    // pattern both MA0042 and CA2007 accept. Both callers rethrow a cancellation
    // request and map the remaining I/O exceptions to a failure (see
    // `IsDownloadFailure`). The `Uri` parameter avoids CA1054 (a `string url`
    // parameter on a public method would re-introduce the rule).
    //
    // The fetch runs in the gate's own process: there is no child here and no
    // ProcessStartInfo of a child to strip, so the interpreter class (#1042) is
    // not taken from the gate's own environment here. The gate does not mutate
    // its own process environment: a global strip would race the other threads,
    // the dotnet host and the test isolation, and the gate's own runtime has
    // read its own words already.
    //
    // #1042's ruling for the fetch is no change - the fetch does not strip
    // the class - and the reason is that the fetch's trust does not rest on
    // the environment: the URL is pinned and the payload is SHA-256 verified
    // before use, so a planted OPENSSL_CONF or OPENSSL_ENGINES cannot make a
    // hostile artifact be fetched or trusted. The gate's own environment is
    // the OPERATOR's, not the checkout's - the class's model is 'the
    // environment is harmless, the repository content is hostile'.
    // DOTNET_STARTUP_HOOKS is read by the host before the gate's first line,
    // so it cannot be un-read. That does not hold for OPENSSL_CONF and
    // OPENSSL_ENGINES: OpenSSL loads them lazily, and a relative path in one
    // resolves against the current directory when the TLS stack first starts.
    public async Task DownloadToFileAsync(
        Uri uri,
        string destinationPath,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using HttpClient client = new() { Timeout = timeout };
        using HttpResponseMessage response = await client
            .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        _ = response.EnsureSuccessStatusCode();
        FileStream destination = File.Create(destinationPath);
        try
        {
            await response.Content.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await destination.DisposeAsync().ConfigureAwait(false);
        }
    }

    // The SHA-256 hash used by both the jscpd executable/tarball pin checks and
    // the dotnet-stryker nupkg pin check. Lowercase hex, one shared format so the
    // pin strings in `JscpdPolicy` and `TestPolicy` compare against the same
    // output. The try/finally with `ConfigureAwait(false)` on `DisposeAsync`
    // matches the dispose pattern the download step uses; see MA0042 / CA2007.
    public static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        FileStream stream = File.OpenRead(path);
        try
        {
            byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            return Convert.ToHexString(hash).ToLower(CultureInfo.InvariantCulture);
        }
        finally
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    // The catch-filter used by both installers' "download failed" branches. A
    // `OperationCanceledException` whose `IsCancellationRequested` is the user's
    // cancel is NOT a download failure; the caller's own rethrow handles that
    // path before this is reached. Everything else here maps to a tool-failure
    // hint that names the URL and the destination path.
    public static bool IsDownloadFailure(Exception ex)
    {
        return ex is HttpRequestException
            or TaskCanceledException
            or IOException
            or UnauthorizedAccessException
            or InvalidOperationException;
    }
}
