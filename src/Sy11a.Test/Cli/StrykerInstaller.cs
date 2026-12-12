using System.Diagnostics;
using System.Globalization;
using System.Text;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Test.Cli;

// Installs the pinned dotnet-stryker tool into the cache (0002 M4 T41, R-090).
// The package is downloaded from nuget.org into <cache>/sy11a-test/stryker/<version>/,
// hashed against the policy, and then 'dotnet tool install --tool-path' runs
// against a generated nuget.config whose only source is the version folder
// itself, so a previously-installed local/global tool or a package in the
// user's NuGet folder can never be picked up. A dotnet-stryker on PATH or as
// a local/global dotnet tool is never used. The class never throws for any of
// the expected failure modes; cancellation still propagates as
// OperationCanceledException.
internal sealed class StrykerInstaller
{
    // The dotnet-stryker package is small but a fresh network round-trip can be
    // slow; five minutes is enough for any real link and a clear failure for
    // an unreachable host. Held here so the install layer's timeout stays
    // visible next to the rest of its configuration;
    // `ToolDownload.DownloadToFileAsync` is the network primitive itself.
    internal static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(5);

    private const string StrykerPackageId = "dotnet-stryker";
    private const string NupkgFileExtension = ".nupkg";
    private const string NuGetOrgFlatContainerBase = "https://api.nuget.org/v3-flatcontainer/";

    private readonly string _cacheRoot;
    private readonly IToolDownload _download;
    private readonly StrykerToolInstaller _installTool;

    public StrykerInstaller(
        string cacheRoot,
        IToolDownload download,
        StrykerToolInstaller installTool)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRoot);
        ArgumentNullException.ThrowIfNull(download);
        ArgumentNullException.ThrowIfNull(installTool);
        _cacheRoot = cacheRoot;
        _download = download;
        _installTool = installTool;
    }

    // The real-world installer: cache root from $XDG_CACHE_HOME or ~/.cache, an
    // HttpClient download with a timeout, and real dotnet via DotnetHost. Tests
    // build their own through the constructor.
    public static StrykerInstaller CreateDefault()
    {
        return new StrykerInstaller(
            ResolveDefaultCacheRoot(),
            new ToolDownload(),
            static async (args, workDir, env, token) =>
            {
                // The default tool install: real dotnet via DotnetHost, the working directory
                // set to the version folder (so no repository nuget.config is picked up),
                // stdout and stderr captured by the shared BuildProcess.OutputCapture so the
                // tail of any non-zero exit is available to the failure message.
                string dotnetPath = DotnetHost.Resolve();
                ProcessStartInfo startInfo = CreateToolInstallStartInfo(dotnetPath, args, workDir, env);

                using Process process = new() { StartInfo = startInfo };
                try
                {
                    if (!process.Start())
                    {
                        return new StrykerToolInstallResult(2, "could not start " + dotnetPath + " in " + workDir);
                    }
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    return new StrykerToolInstallResult(2, "could not start " + dotnetPath + " in " + workDir + ": " + ex.Message);
                }
                catch (InvalidOperationException ex)
                {
                    return new StrykerToolInstallResult(2, "could not start " + dotnetPath + " in " + workDir + ": " + ex.Message);
                }

                // #1481: the start info redirects stdin (the Gate's
                // ChildProcessStartInfo.Create), and the pipe is closed here -
                // the install reads end-of-file, never the caller's terminal;
                // a failed close has killed the tree and is the could-not-start answer.
                if (ChildProcessStartInfo.CloseStandardInput(process) is { } closeFailure)
                {
                    return new StrykerToolInstallResult(2, "could not start " + dotnetPath + " in " + workDir + ": " + closeFailure);
                }

                BuildProcess.OutputCapture capture = new();
                capture.Start(process);
                try
                {
                    await process.WaitForExitAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    ProcessHelpers.KillProcessTree(process);
                    throw;
                }

                string output = await capture.DrainAsync(process, token).ConfigureAwait(false);
                return new StrykerToolInstallResult(process.ExitCode, output);
            });
    }

    // Returns the absolute path of <cache>/sy11a-test/stryker/<version>/tool/dotnet-stryker
    // on success, or a StrykerInstallResult.Failure. Cancellation propagates as
    // OperationCanceledException.
    public async Task<StrykerInstallResult> EnsureInstalledAsync(CancellationToken cancellationToken)
    {
        string versionDirectory = Path.Combine(_cacheRoot, "sy11a-test", "stryker", TestPolicy.StrykerVersion);
        const string nupkgName = StrykerPackageId + "." + TestPolicy.StrykerVersion + NupkgFileExtension;
        string nupkgPath = Path.Combine(versionDirectory, nupkgName);
        string toolDirectory = Path.Combine(versionDirectory, "tool");
        string toolPath = Path.Combine(toolDirectory, StrykerPackageId);
        string packagesDirectory = Path.Combine(versionDirectory, "packages");
        string nugetConfigPath = Path.Combine(versionDirectory, "nuget.config");

        if (!File.Exists(nupkgPath))
        {
            // The cached tool was installed without a verified nupkg (or the
            // nupkg was removed out from under it): drop the tool and the
            // (private) packages cache so the install below runs against the
            // nupkg we are about to verify.
            StrykerInstallResult? cleanup = DeleteIfPresent(toolDirectory, packagesDirectory);
            if (cleanup is not null)
            {
                return cleanup;
            }
        }

        StrykerInstallResult? nupkgProblem = await EnsureNupkgAsync(nupkgPath, nupkgName, TestPolicy.StrykerVersion, versionDirectory, TestPolicy.StrykerPackageSha256, cancellationToken).ConfigureAwait(false);
        if (nupkgProblem is not null)
        {
            return nupkgProblem;
        }

        if (File.Exists(toolPath))
        {
            return StrykerInstallResult.Ok(toolPath, versionDirectory);
        }

        return await InstallToolAsync(TestPolicy.StrykerVersion, versionDirectory, toolDirectory, packagesDirectory, nugetConfigPath, cancellationToken).ConfigureAwait(false);
    }

    // Steps 1 and 2: hash an existing nupkg and, if missing, download and
    // verify a fresh one. Returns null on success; a StrykerInstallResult.Failure
    // on a hash mismatch, a download failure, or an I/O problem. Cancellation
    // propagates.
    private async Task<StrykerInstallResult?> EnsureNupkgAsync(
        string nupkgPath,
        string nupkgName,
        string version,
        string versionDirectory,
        string expectedHash,
        CancellationToken cancellationToken)
    {
        if (File.Exists(nupkgPath))
        {
            return await CheckHashAsync(nupkgPath, versionDirectory, expectedHash, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            _ = Directory.CreateDirectory(versionDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StrykerInstallResult.Fail("could not create folder '" + versionDirectory + "': " + ex.Message);
        }

        string url = NuGetOrgFlatContainerBase + StrykerPackageId + "/" + version + "/" + nupkgName;
        string tempPath = Path.Combine(versionDirectory, nupkgName + "." + Guid.NewGuid().ToString("N") + ".tmp");
        return await DownloadAndPlaceNupkgAsync(tempPath, nupkgPath, url, version, versionDirectory, expectedHash, cancellationToken).ConfigureAwait(false);
    }

    // Download the nupkg to a uniquely-named temp file, hash it, and move it
    // into place. The temp is always deleted in the finally block. A move that
    // loses to a concurrent run (the destination already exists) is treated as
    // a cache hit on the existing file.
    private async Task<StrykerInstallResult?> DownloadAndPlaceNupkgAsync(
        string tempPath,
        string nupkgPath,
        string url,
        string version,
        string versionDirectory,
        string expectedHash,
        CancellationToken cancellationToken)
    {
        try
        {
            try
            {
                await _download.DownloadToFileAsync(new Uri(url), tempPath, DownloadTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ToolDownload.IsDownloadFailure(ex))
            {
                return StrykerInstallResult.Fail(
                    "could not download dotnet-stryker " + version + " from '" + url + "': " + ex.Message
                    + ". Install it by hand: download '" + url + "' (SHA-256 " + expectedHash + ") and place it at '" + nupkgPath + "'");
            }

            StrykerInstallResult? hashProblem = await CheckHashAsync(tempPath, versionDirectory, expectedHash, cancellationToken).ConfigureAwait(false);
            if (hashProblem is not null)
            {
                return hashProblem;
            }

            try
            {
                File.Move(tempPath, nupkgPath);
            }
            catch (IOException) when (File.Exists(nupkgPath))
            {
                return await CheckHashAsync(nupkgPath, versionDirectory, expectedHash, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return StrykerInstallResult.Fail("could not move the downloaded nupkg to '" + nupkgPath + "': " + ex.Message);
            }

            return null;
        }
        finally
        {
            DeleteIfExists(tempPath);
        }
    }

    // Step 3: install the tool into <versionDirectory>/tool/ with a private
    // nuget.config (so the repository's own nuget.config is not picked up)
    // and a private NUGET_PACKAGES folder (so a package already in the user's
    // global NuGet folder cannot be used unverified). A non-zero exit is a
    // failure carrying the tail of its output.
    private async Task<StrykerInstallResult> InstallToolAsync(
        string version,
        string versionDirectory,
        string toolDirectory,
        string packagesDirectory,
        string nugetConfigPath,
        CancellationToken cancellationToken)
    {
        try
        {
            _ = Directory.CreateDirectory(packagesDirectory);
            _ = Directory.CreateDirectory(toolDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StrykerInstallResult.Fail("could not create the tool install folders: " + ex.Message);
        }

        try
        {
            await File.WriteAllTextAsync(nugetConfigPath, BuildNuGetConfig(versionDirectory), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StrykerInstallResult.Fail("could not write '" + nugetConfigPath + "': " + ex.Message);
        }

        IReadOnlyList<string> arguments =
        [
            "tool",
            "install",
            StrykerPackageId,
            "--version",
            version,
            "--tool-path",
            toolDirectory,
            "--configfile",
            nugetConfigPath,
        ];
        IReadOnlyDictionary<string, string> environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["NUGET_PACKAGES"] = packagesDirectory,
        };

        StrykerToolInstallResult result = await _installTool(arguments, versionDirectory, environment, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode is not 0)
        {
            string exitCodeText = result.ExitCode.ToString(CultureInfo.InvariantCulture);
            return StrykerInstallResult.Fail(
                "'dotnet tool install dotnet-stryker " + version + "' failed (exit " + exitCodeText + ")."
                + " Output tail:" + Environment.NewLine + OutputTail.Tail(result.Output, 20));
        }

        return StrykerInstallResult.Ok(Path.Combine(toolDirectory, StrykerPackageId), versionDirectory);
    }

    // #1246: the gate's environment allowlist first (every host word
    // outside that list is gone), then the NuGet home words (NuGet resolves
    // its home and the global-packages root from these before HOME, so the
    // install must see them to use the same root the build uses), then the
    // caller's own words (the install's NuGet and dotnet settings) are set,
    // so they stay.
    internal static ProcessStartInfo CreateToolInstallStartInfo(
        string dotnetPath,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment)
    {
        ProcessStartInfo startInfo = ChildProcessStartInfo.Create(dotnetPath, arguments, workingDirectory);
        GateEnvironment.ApplyAllowlist(startInfo, dotnetPath);
        NuGetHomeWords.CopyFromHost(startInfo);
        foreach (KeyValuePair<string, string> entry in environment)
        {
            startInfo.Environment[entry.Key] = entry.Value;
        }

        return startInfo;
    }

    // The cache root: $XDG_CACHE_HOME when set and absolute, else ~/.cache
    // (XDG Base Directory Specification). Exposed so tests can assert on the
    // default resolution without exposing the env var to the public surface.
    internal static string ResolveDefaultCacheRoot()
        => ToolDownload.CacheRoot();

    private static async Task<StrykerInstallResult?> CheckHashAsync(string nupkgPath, string versionDirectory, string expectedHash, CancellationToken cancellationToken)
    {
        string actualHash;
        try
        {
            actualHash = await ToolDownload.ComputeSha256Async(nupkgPath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StrykerInstallResult.Fail("could not hash '" + nupkgPath + "': " + ex.Message);
        }

        if (string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return StrykerInstallResult.Fail(
            "the file '" + nupkgPath + "' has SHA-256 '" + actualHash + "' but the policy pins '" + expectedHash + "'; delete the folder '" + versionDirectory + "' and re-run");
    }

    private static StrykerInstallResult? DeleteIfPresent(string toolDirectory, string packagesDirectory)
    {
        try
        {
            Directory.Delete(toolDirectory, recursive: true);
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StrykerInstallResult.Fail("could not delete '" + toolDirectory + "': " + ex.Message);
        }

        try
        {
            Directory.Delete(packagesDirectory, recursive: true);
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StrykerInstallResult.Fail("could not delete '" + packagesDirectory + "': " + ex.Message);
        }

        return null;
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

    // The generated nuget.config: the only source is the version folder itself
    // (where the verified nupkg already lives). <clear /> first so no inherited
    // source is used; no machine-wide config is read at this scope (the tool
    // install is launched with the working directory set to the version folder,
    // which keeps the repository's nuget.config out of the way as well).
    private static string BuildNuGetConfig(string versionDirectory)
    {
        string sourceValue = versionDirectory.Replace('\\', '/').TrimEnd('/') + "/";
        StringBuilder content = new();
        _ = content.AppendLine("<configuration>");
        _ = content.AppendLine("  <packageSources>");
        _ = content.AppendLine("    <clear />");
        _ = content.Append("    <add key=\"local\" value=\"").Append(sourceValue).AppendLine("\" />");
        _ = content.AppendLine("  </packageSources>");
        _ = content.AppendLine("</configuration>");
        return content.ToString();
    }
}
