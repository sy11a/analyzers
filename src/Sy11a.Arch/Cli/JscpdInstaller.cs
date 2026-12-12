using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// Installs the pinned jscpd binary into the cache (spec R-044, S-4). The cache root is
// `$XDG_CACHE_HOME/sy11a-arch` when `XDG_CACHE_HOME` is set and absolute, else
// `~/.cache/sy11a-arch` (XDG Base Directory Specification, mirroring StrykerInstaller in
// `Sy11a.Test`). On every `check` the installer is the first thing the gate does: a download
// failure, hash mismatch or no network with an empty cache aborts the run with `SY-JSCPD`
// before any rule pass runs (S-4).
//
// The installer never looks up `jscpd` on `PATH` and never uses npm: every machine runs the
// same binary the pin names.
//
// The cache layout is `<cacheRoot>/sy11a-arch/jscpd/<version>/<executable>`. The temp files
// used during download and verification also live under the version folder, so the version
// folder is self-contained and removable.
//
// The runner is split into a thin "what is wrong" return and the actual file moves, so a
// future test (or another tool) can drive the same path with a fake clock or a fake downloader.
internal static class JscpdInstaller
{
    // The dotnet-stryker nupkg is small but a fresh network round-trip can be slow; five
    // minutes is enough for any real link and a clear failure for an unreachable host.
    // Held here so the install layer's timeout stays visible next to the rest of its
    // configuration; `ToolDownload.DownloadToFileAsync` is the network primitive itself.
    private static readonly TimeSpan _downloadTimeout = TimeSpan.FromMinutes(5);

    public static string ExecutablePath(JscpdPlatform platform)
        => Path.Combine(VersionDirectory(), platform.Executable);

    public static string VersionDirectory()
        => Path.Combine(ToolDownload.CacheRoot(), "sy11a-arch", "jscpd", JscpdPolicy.Version);

    // The full path the runner will hand back to the gate. A `JscpdInstallFailure` on any
    // failure (an unsupported platform, a hash mismatch, an empty cache with no network, a
    // download or extract error); the message carries the hint the brief asks for (asset
    // URL, expected executable hash, and the cache path a hand-verified binary should be
    // placed at). For a mismatching cached file, the hint includes the exact `rm` (Unix) or
    // `del` (Windows) command with the full path, so the user recovers in one step
    // (review 2026-10-13).
    public static async Task<JscpdInstallResult> EnsureInstalledAsync(
        JscpdPlatform? platform,
        CancellationToken cancellationToken)
    {
        // The host platform is resolved by the caller and can be outside the pin table.
        // The refusal is the tool's own failure shape - the SY-JSCPD tool problem the
        // caller reports - and never an exception out of the install.
        if (platform is null)
        {
            return JscpdInstallResult.Fail(
                "jscpd is not built for this platform (the pin table covers linux-x64 (gnu and musl), linux-arm64 (gnu and musl), osx-x64, osx-arm64, win-x64 and win-arm64). Install it by hand at the path below and re-run");
        }

        string versionDirectory;
        string executablePath;
        try
        {
            versionDirectory = VersionDirectory();
            executablePath = ExecutablePath(platform);
        }

        // #1094 (the #972 review's minor 1): the cache root cannot be
        // computed under a home that is not an absolute path, and the cache
        // root is the parent of the binary this installer places. The
        // refusal is answered here with the tool's own failure shape - the
        // SY-JSCPD tool problem the caller reports - and never as an
        // exception out of the install.
        catch (ToolCacheRootException ex)
        {
            return JscpdInstallResult.Fail(ex.Message);
        }

        string assetUrl = JscpdPolicy.DownloadUrl(platform);

        JscpdInstallResult? cacheDirectoryProblem = TryCreateCacheDirectory(versionDirectory, platform, assetUrl, executablePath);
        if (cacheDirectoryProblem is not null)
        {
            return cacheDirectoryProblem;
        }

        if (File.Exists(executablePath))
        {
            string? mismatch = await VerifySha256Async(
                executablePath,
                platform.ExecutableSha256,
                mismatchPath: executablePath,
                platform,
                executableHintPath: ExecutablePath(platform),
                hintOnError: ex => HashErrorHint("cached executable", executablePath, ex),
                hintOnMismatch: actual => HashMismatchHint("cached executable", executablePath, actual, platform.ExecutableSha256),
                cancellationToken).ConfigureAwait(false);
            return mismatch is null ? JscpdInstallResult.Ok(platform, executablePath) : JscpdInstallResult.Fail(mismatch);
        }

        return await DownloadAndPlaceAsync(platform, assetUrl, executablePath, versionDirectory, cancellationToken).ConfigureAwait(false);
    }

    private static JscpdInstallResult? TryCreateCacheDirectory(string versionDirectory, JscpdPlatform platform, string assetUrl, string executablePath)
    {
        try
        {
            _ = Directory.CreateDirectory(versionDirectory);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return JscpdInstallResult.Fail(BuildHint(platform, assetUrl, executablePath, mismatchPath: null, extraNote: $"could not create cache directory '{versionDirectory}': {ex.Message}"));
        }
    }

    private static async Task<JscpdInstallResult> DownloadAndPlaceAsync(
        JscpdPlatform platform,
        string assetUrl,
        string executablePath,
        string versionDirectory,
        CancellationToken cancellationToken)
    {
        string tarballTempPath = Path.Combine(versionDirectory, platform.Asset + "." + Guid.NewGuid().ToString("N") + ".tmp");
        string extractTempPath = Path.Combine(versionDirectory, platform.Executable + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            return await DownloadVerifyAndMoveAsync(platform, assetUrl, executablePath, tarballTempPath, extractTempPath, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            DeleteIfExists(tarballTempPath);
            DeleteIfExists(extractTempPath);
        }
    }

    private static async Task<JscpdInstallResult> DownloadVerifyAndMoveAsync(
        JscpdPlatform platform,
        string assetUrl,
        string executablePath,
        string tarballTempPath,
        string extractTempPath,
        CancellationToken cancellationToken)
    {
        try
        {
            await new ToolDownload().DownloadToFileAsync(new Uri(assetUrl), tarballTempPath, _downloadTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ToolDownload.IsDownloadFailure(ex))
        {
            return JscpdInstallResult.Fail(BuildHint(platform, assetUrl, executablePath, mismatchPath: null, extraNote: $"could not download '{assetUrl}': {ex.Message}"));
        }

        string? tarballProblem = await VerifySha256Async(
            tarballTempPath,
            platform.TarballSha256,
            mismatchPath: null,
            platform,
            executableHintPath: ExecutablePath(platform),
            hintOnError: ex => HashErrorHint("downloaded tarball", tarballTempPath, ex),
            hintOnMismatch: actual => HashMismatchHint("downloaded tarball", tarballTempPath, actual, platform.TarballSha256),
            cancellationToken).ConfigureAwait(false);
        if (tarballProblem is not null)
        {
            return JscpdInstallResult.Fail(tarballProblem);
        }

        string? extractProblem = await ExtractExecutableAsync(tarballTempPath, extractTempPath, platform, cancellationToken).ConfigureAwait(false);
        if (extractProblem is not null)
        {
            return JscpdInstallResult.Fail(extractProblem);
        }

        string? extractedHashProblem = await VerifySha256Async(
            extractTempPath,
            platform.ExecutableSha256,
            mismatchPath: extractTempPath,
            platform,
            executableHintPath: ExecutablePath(platform),
            hintOnError: ex => HashErrorHint("cached executable", extractTempPath, ex),
            hintOnMismatch: actual => HashMismatchHint("cached executable", extractTempPath, actual, platform.ExecutableSha256),
            cancellationToken).ConfigureAwait(false);
        if (extractedHashProblem is not null)
        {
            return JscpdInstallResult.Fail(extractedHashProblem);
        }

        return await PlaceExecutableAsync(extractTempPath, executablePath, platform, assetUrl, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<JscpdInstallResult> PlaceExecutableAsync(
        string extractTempPath,
        string executablePath,
        JscpdPlatform platform,
        string assetUrl,
        CancellationToken cancellationToken)
    {
        EnsureExecutableBit(extractTempPath);

        try
        {
            File.Move(extractTempPath, executablePath);
        }
        catch (IOException) when (File.Exists(executablePath))
        {
            // Another process won the race (S-4: verify theirs, do not overwrite).
            string? theirProblem = await VerifySha256Async(
                executablePath,
                platform.ExecutableSha256,
                mismatchPath: executablePath,
                platform,
                executableHintPath: ExecutablePath(platform),
                hintOnError: ex => HashErrorHint("cached executable", executablePath, ex),
                hintOnMismatch: actual => HashMismatchHint("cached executable", executablePath, actual, platform.ExecutableSha256),
                cancellationToken).ConfigureAwait(false);
            return theirProblem is null ? JscpdInstallResult.Ok(platform, executablePath) : JscpdInstallResult.Fail(theirProblem);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return JscpdInstallResult.Fail(BuildHint(platform, assetUrl, executablePath, mismatchPath: null, extraNote: $"could not move the downloaded executable to '{executablePath}': {ex.Message}"));
        }

        return JscpdInstallResult.Ok(platform, executablePath);
    }

    // The hint the gate's SY-JSCPD message carries: the asset URL, the expected SHA-256
    // and the full cache path. For a mismatching cached file the hint also carries the exact
    // `rm`/`del` command with the full path, and notes that the next run downloads and
    // verifies the binary again so the user recovers in one step.
    public static string BuildHint(JscpdPlatform platform, string assetUrl, string executablePath, string? mismatchPath, string extraNote)
    {
        StringBuilder sb = new();
        _ = sb.Append(CultureInfo.InvariantCulture, $"{extraNote}. Install jscpd by hand: download '{assetUrl}' (SHA-256 {platform.TarballSha256}), extract it, and verify the executable's SHA-256 is {platform.ExecutableSha256}; place it at '{executablePath}'");
        if (!string.IsNullOrEmpty(mismatchPath))
        {
            string removeCommand = OperatingSystem.IsWindows()
                ? $"del \"{mismatchPath}\""
                : $"rm '{mismatchPath}'";
            _ = sb.Append(CultureInfo.InvariantCulture, $". Or remove the mismatching cached file with `{removeCommand}`; the next run then downloads and verifies it again");
        }

        return sb.ToString();
    }

    // The hint of a hash that could not be computed: what could not be hashed, its path
    // and the error that stopped it.
    private static string HashErrorHint(string what, string path, Exception ex)
        => $"could not hash the {what} '{path}': {ex.Message}";

    // The hint of a hash that does not match the pin: what did not match, its path, the
    // hash it has and the hash the policy pins.
    private static string HashMismatchHint(string what, string path, string actual, string pinned)
        => $"the {what} '{path}' has SHA-256 '{actual}' but the policy pins '{pinned}'";

    // The SHA-256 verify step shared by the tarball (downloaded) and executable (cached)
    // checks. Both compute the hash of a file, compare it to a pinned value, and build the
    // same `BuildHint` shape on a hash exception or a mismatch; only the `extraNote` text
    // (what file, what hash, what pin) and the `mismatchPath` (the executable mismatch
    // path is itself, the tarball mismatch path is null because there is no cached file
    // yet) differ. The callers spell their own hint lambdas at the call site, with the
    // shared text of `HashErrorHint` / `HashMismatchHint`.
    private static async Task<string?> VerifySha256Async(
        string filePath,
        string expectedHash,
        string? mismatchPath,
        JscpdPlatform platform,
        string executableHintPath,
        Func<Exception, string> hintOnError,
        Func<string, string> hintOnMismatch,
        CancellationToken cancellationToken)
    {
        string actualHash;
        try
        {
            actualHash = await ToolDownload.ComputeSha256Async(filePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return BuildHint(platform, JscpdPolicy.DownloadUrl(platform), executableHintPath, mismatchPath, hintOnError(ex));
        }

        if (string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return BuildHint(platform, JscpdPolicy.DownloadUrl(platform), executableHintPath, mismatchPath, hintOnMismatch(actualHash));
    }

    // Decompress the tarball with GZip, then walk it with `TarReader` and copy the entry whose
    // file name equals the pinned executable. The jscpd release assets are a tar with two
    // entries (`<executable>` and `LICENSE`), both regular files; returns null on success,
    // else the SY-JSCPD hint.
    internal static async Task<string?> ExtractExecutableAsync(
        string tarballPath,
        string targetPath,
        JscpdPlatform platform,
        CancellationToken cancellationToken)
    {
        try
        {
            bool found = await OpenTarAndCopyEntryAsync(tarballPath, targetPath, platform, cancellationToken).ConfigureAwait(false);
            return found
                ? null
                : BuildHint(platform, JscpdPolicy.DownloadUrl(platform), ExecutablePath(platform), mismatchPath: null, extraNote: $"the downloaded tarball '{tarballPath}' did not contain a '{platform.Executable}' entry");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or EndOfStreamException or FormatException)
        {
            return BuildHint(platform, JscpdPolicy.DownloadUrl(platform), ExecutablePath(platform), mismatchPath: null, extraNote: $"could not extract '{platform.Executable}' from the downloaded tarball '{tarballPath}': {ex.Message}");
        }
    }

    // Opens the tarball, walks it via TarReader, and copies the entry whose file name
    // matches the pinned executable. Returns true when a match is copied, false when the
    // reader runs out of entries without one.
    private static async Task<bool> OpenTarAndCopyEntryAsync(
        string tarballPath,
        string targetPath,
        JscpdPlatform platform,
        CancellationToken cancellationToken)
    {
        FileStream tarballStream = File.OpenRead(tarballPath);
        await using (tarballStream.ConfigureAwait(false))
        {
            GZipStream gzipStream = new(tarballStream, CompressionMode.Decompress);
            await using (gzipStream.ConfigureAwait(false))
            {
                TarReader reader = new(gzipStream, leaveOpen: false);
                await using (reader.ConfigureAwait(false))
                {
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        TarEntry? entry = await reader.GetNextEntryAsync(copyData: false, cancellationToken).ConfigureAwait(false);
                        if (entry is null)
                        {
                            return false;
                        }

                        if (!string.Equals(Path.GetFileName(entry.Name), platform.Executable, StringComparison.Ordinal)
                            || entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                            || entry.DataStream is null)
                        {
                            continue;
                        }

                        FileStream fileStream = File.Create(targetPath);
                        await using (fileStream.ConfigureAwait(false))
                        {
                            await entry.DataStream.CopyToAsync(fileStream, cancellationToken).ConfigureAwait(false);
                        }

                        return true;
                    }
                }
            }
        }
    }

    private static void EnsureExecutableBit(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        catch (IOException) { }
        catch (ArgumentException) { }
        catch (NotSupportedException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void DeleteIfExists(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
