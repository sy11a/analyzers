using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The installer accepts only `TestPolicy.StrykerPackageSha256` as the expected hash, and a test cannot make
// a nupkg with that hash. So the success path and the tool-install seam (reached only after the hash
// matches) are not reachable here; every test below is a hash-mismatch, download-failure or cleanup path.
[Collection(ConsoleCollection.Name)]
public sealed class StrykerInstallerTests : IDisposable
{
    // The Stryker version the installer pins; this is TestPolicy.StrykerVersion itself.
    private const string StrykerVersion = TestPolicy.StrykerVersion;
    private const string NupkgName = "dotnet-stryker.5.0.0.nupkg";
    private const string NupkgUrl = "https://api.nuget.org/v3-flatcontainer/dotnet-stryker/5.0.0/" + NupkgName;

    private static readonly byte[] _fakeNupkg = [1, 2, 3, 4, 5];

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string VersionDirectory => _temp.Combine("sy11a-test", "stryker", StrykerVersion);

    private StrykerInstaller CreateInstaller(IToolDownload download, List<IReadOnlyList<string>>? toolInstalls = null)
    {
        return new StrykerInstaller(
            _temp.Path,
            download,
            (arguments, _, _, _) =>
            {
                toolInstalls?.Add(arguments);
                return Task.FromResult(new StrykerToolInstallResult(0, string.Empty));
            });
    }

    // The download double that writes the content to the destination, recording each download it completed.
    private sealed class WritingDownload(byte[] content, List<(string Url, string Destination)>? calls = null) : IToolDownload
    {
        public async Task DownloadToFileAsync(Uri uri, string destinationPath, TimeSpan timeout, CancellationToken cancellationToken)
        {
            await File.WriteAllBytesAsync(destinationPath, content, cancellationToken);
            calls?.Add((uri.AbsoluteUri, destinationPath));
        }
    }

    // The download double that fails at once.
    private sealed class ThrowingDownload(Exception exception) : IToolDownload
    {
        public Task DownloadToFileAsync(Uri uri, string destinationPath, TimeSpan timeout, CancellationToken cancellationToken)
            => throw exception;
    }

    // The download double that writes the content and then fails, as a connection that resets after the first bytes.
    private sealed class WriteThenThrowDownload(byte[] content, Exception exception) : IToolDownload
    {
        public async Task DownloadToFileAsync(Uri uri, string destinationPath, TimeSpan timeout, CancellationToken cancellationToken)
        {
            await File.WriteAllBytesAsync(destinationPath, content, cancellationToken);
            throw exception;
        }
    }

    // The download double that cancels the caller's token and then honours it.
    private sealed class CancellingDownload(CancellationTokenSource cancellation) : IToolDownload
    {
        public async Task DownloadToFileAsync(Uri uri, string destinationPath, TimeSpan timeout, CancellationToken cancellationToken)
        {
            await cancellation.CancelAsync();
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    [Fact]
    public async Task EnsureInstalled_FailsAndInstallsNothing_WhenTheDownloadedHashDiffersAsync()
    {
        List<(string Url, string Destination)> downloads = [];
        List<IReadOnlyList<string>> toolInstalls = [];
        StrykerInstaller installer = CreateInstaller(new WritingDownload(_fakeNupkg, downloads), toolInstalls);

        StrykerInstallResult result = await installer.EnsureInstalledAsync(TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccess);
        Assert.Null(result.ExecutablePath);
        Assert.Null(result.VersionDirectory);
        Assert.Contains(TestPolicy.StrykerPackageSha256, result.FailureMessage, StringComparison.Ordinal);
        (string url, string destination) = Assert.Single(downloads);
        Assert.Equal(NupkgUrl, url);
        Assert.Equal(VersionDirectory, Path.GetDirectoryName(destination));
        Assert.Empty(toolInstalls);
        Assert.Empty(Directory.GetFileSystemEntries(VersionDirectory));
    }

    [Fact]
    public async Task EnsureInstalled_FailsWithoutDownloading_WhenTheCachedNupkgHasTheWrongHashAsync()
    {
        string nupkgPath = Path.Combine(VersionDirectory, NupkgName);
        _ = Directory.CreateDirectory(VersionDirectory);
        await File.WriteAllBytesAsync(nupkgPath, _fakeNupkg, TestContext.Current.CancellationToken);
        List<(string Url, string Destination)> downloads = [];
        List<IReadOnlyList<string>> toolInstalls = [];
        StrykerInstaller installer = CreateInstaller(new WritingDownload(_fakeNupkg, downloads), toolInstalls);

        StrykerInstallResult result = await installer.EnsureInstalledAsync(TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccess);
        Assert.Contains(nupkgPath, result.FailureMessage, StringComparison.Ordinal);
        Assert.Contains(TestPolicy.StrykerPackageSha256, result.FailureMessage, StringComparison.Ordinal);
        Assert.Empty(downloads);
        Assert.Empty(toolInstalls);
        Assert.Equal(_fakeNupkg, await File.ReadAllBytesAsync(nupkgPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EnsureInstalled_DeletesTheToolAndPackagesFolders_WhenTheNupkgIsMissingAsync()
    {
        string toolDirectory = Path.Combine(VersionDirectory, "tool");
        string packagesDirectory = Path.Combine(VersionDirectory, "packages");
        _ = _temp.WriteFile(Path.Combine("sy11a-test", "stryker", StrykerVersion, "tool", "dotnet-stryker"), "stale");
        _ = _temp.WriteFile(Path.Combine("sy11a-test", "stryker", StrykerVersion, "packages", "stale.txt"), "stale");
        List<(string Url, string Destination)> downloads = [];
        StrykerInstaller installer = CreateInstaller(new WritingDownload(_fakeNupkg, downloads));

        StrykerInstallResult result = await installer.EnsureInstalledAsync(TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccess);
        _ = Assert.Single(downloads);
        Assert.False(Directory.Exists(toolDirectory));
        Assert.False(Directory.Exists(packagesDirectory));
    }

    [Fact]
    public async Task EnsureInstalled_KeepsTheToolFolder_WhenTheNupkgIsCachedAsync()
    {
        string toolFile = _temp.WriteFile(Path.Combine("sy11a-test", "stryker", StrykerVersion, "tool", "dotnet-stryker"), "tool");
        await File.WriteAllBytesAsync(Path.Combine(VersionDirectory, NupkgName), _fakeNupkg, TestContext.Current.CancellationToken);
        StrykerInstaller installer = CreateInstaller(new WritingDownload(_fakeNupkg));

        StrykerInstallResult result = await installer.EnsureInstalledAsync(TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccess);
        Assert.True(File.Exists(toolFile));
    }

    [Theory]
    [InlineData("http")]
    [InlineData("io")]
    [InlineData("unauthorized")]
    [InlineData("invalid-operation")]
    [InlineData("timeout")]
    public async Task EnsureInstalled_ReturnsAFailure_WhenTheDownloaderThrowsAsync(string kind)
    {
        Exception error = kind switch
        {
            "http" => new HttpRequestException("no route"),
            "io" => new IOException("disk full"),
            "unauthorized" => new UnauthorizedAccessException("denied"),
            "invalid-operation" => new InvalidOperationException("bad uri"),
            _ => new TaskCanceledException("timed out"),
        };
        List<IReadOnlyList<string>> toolInstalls = [];
        StrykerInstaller installer = CreateInstaller(new ThrowingDownload(error), toolInstalls);

        StrykerInstallResult result = await installer.EnsureInstalledAsync(TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccess);
        Assert.Contains("could not download dotnet-stryker 5.0.0", result.FailureMessage, StringComparison.Ordinal);
        Assert.Contains(error.Message, result.FailureMessage, StringComparison.Ordinal);
        Assert.Contains(NupkgUrl, result.FailureMessage, StringComparison.Ordinal);
        Assert.Empty(toolInstalls);
        Assert.False(File.Exists(Path.Combine(VersionDirectory, NupkgName)));
    }

    [Fact]
    public async Task EnsureInstalled_RemovesTheTempFile_WhenTheDownloaderFailsAfterWritingAsync()
    {
        StrykerInstaller installer = CreateInstaller(new WriteThenThrowDownload(_fakeNupkg, new IOException("connection reset")));

        StrykerInstallResult result = await installer.EnsureInstalledAsync(TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccess);
        Assert.Empty(Directory.GetFileSystemEntries(VersionDirectory));
    }

    [Fact]
    public async Task EnsureInstalled_PropagatesCancellationAsync()
    {
        using CancellationTokenSource cancellation = new();
        StrykerInstaller installer = CreateInstaller(new CancellingDownload(cancellation));

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await installer.EnsureInstalledAsync(cancellation.Token));
    }

    [Fact]
    public async Task EnsureInstalled_PropagatesCancellation_WhenTheTokenIsAlreadyCancelledAsync()
    {
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();
        StrykerInstaller installer = CreateInstaller(new WritingDownload(_fakeNupkg));

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await installer.EnsureInstalledAsync(cancellation.Token));
    }

    [Fact]
    public void Constructor_RejectsABlankCacheRoot()
    {
        WritingDownload downloader = new(_fakeNupkg);

        _ = Assert.Throws<ArgumentException>(
            () => new StrykerInstaller(" ", downloader, (_, _, _, _) => Task.FromResult(new StrykerToolInstallResult(0, string.Empty))));
    }

    [Fact]
    public void ResolveDefaultCacheRoot_IsAnAbsolutePath()
        => Assert.True(Path.IsPathRooted(StrykerInstaller.ResolveDefaultCacheRoot()));

    [Fact]
    public void StrykerInstallResult_OkIsASuccess_AndFailIsNot()
    {
        StrykerInstallResult ok = StrykerInstallResult.Ok("/c/tool/dotnet-stryker", "/c");
        StrykerInstallResult failed = StrykerInstallResult.Fail("nope");

        Assert.True(ok.IsSuccess);
        Assert.Equal("/c", ok.VersionDirectory);
        Assert.False(failed.IsSuccess);
        Assert.Equal("nope", failed.FailureMessage);
    }
}
