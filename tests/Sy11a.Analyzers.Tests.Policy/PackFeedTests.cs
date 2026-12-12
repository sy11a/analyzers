using System.IO.Compression;
using System.Runtime.Versioning;
using Sy11a.Lint.Tests;
using Xunit;
using Xunit.Sdk;

namespace Sy11a.Analyzers.Tests;

/// <summary>
/// #1128: the run-scoped analyzer feed packs once per run under the pack lock, checks the packed assembly against the
/// build's, and hands the feed out read-only. The pack step here is a fake that writes a nupkg, so no real pack runs.
/// </summary>
public sealed class PackFeedTests : IDisposable
{
    private const string PackageFileName = "Sy11a.Analyzers.9.9.9.nupkg";

    private static readonly string[] _assemblies =
    [
        "Sy11a.Analyzers.Architecture",
        "Sy11a.Analyzers.Policy",
        "Sy11a.Analyzers.Suppressors",
        "Sy11a.Analyzers.TestGate",
        "Sy11a.Metrics",
    ];

    private static readonly byte[] _builtBytes = [1, 2, 3, 4];

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-packfeed-").FullName;

    private int _packs;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string BuiltSourceRoot()
    {
        string source = Path.Combine(_root, "src");
        foreach (string name in _assemblies)
        {
            string folder = Path.Combine(source, name, "bin", "Release", "netstandard2.0");
            _ = Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, name + ".dll"), _builtBytes);
        }

        return source;
    }

    private PackFeed NewFeed(byte[] packedBytes)
    {
        return new PackFeed(
            (feedDirectory, _) =>
            {
                _packs++;
                WriteNupkg(Path.Combine(feedDirectory, PackageFileName), packedBytes);
                return Task.CompletedTask;
            },
            BuiltSourceRoot());
    }

    private static void WriteNupkg(string path, byte[] analyzerBytes)
    {
        using ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (string name in _assemblies)
        {
            ZipArchiveEntry entry = archive.CreateEntry("analyzers/dotnet/cs/" + name + ".dll");
            using Stream stream = entry.Open();
            stream.Write(analyzerBytes);
        }
    }

    [Fact]
    public async Task ASecondCall_WithTheMarkerPresent_DoesNotPackAgainAsync()
    {
        string runDirectory = Path.Combine(_root, "run");
        PackFeed feed = NewFeed(_builtBytes);

        PackedFeed first = await feed.GetOrCreateAsync(runDirectory, Path.Combine(_root, "unused"), TestContext.Current.CancellationToken);
        PackedFeed second = await feed.GetOrCreateAsync(runDirectory, Path.Combine(_root, "unused"), TestContext.Current.CancellationToken);

        Assert.Equal(1, _packs);
        Assert.True(first.PackedByThisCall);
        Assert.False(second.PackedByThisCall);
        Assert.Equal(first.PackagePath, second.PackagePath);
        Assert.Equal(Path.Combine(runDirectory, "pack-feed"), second.Directory);
        Assert.Equal("9.9.9", second.Version);
        Assert.True(File.Exists(first.PackagePath + PackFeed.MarkerSuffix));
    }

    [Fact]
    public async Task AnotherFeedInstance_OfTheSameRun_FindsTheFeedReadyAsync()
    {
        string runDirectory = Path.Combine(_root, "run");
        _ = await NewFeed(_builtBytes).GetOrCreateAsync(runDirectory, Path.Combine(_root, "unused"), TestContext.Current.CancellationToken);

        PackedFeed later = await NewFeed(_builtBytes).GetOrCreateAsync(runDirectory, Path.Combine(_root, "unused"), TestContext.Current.CancellationToken);

        Assert.Equal(1, _packs);
        Assert.False(later.PackedByThisCall);
    }

    [Fact]
    public async Task PackedAssemblies_ThatAreNotTheBuiltOnes_FailsAndLeavesNoMarkerAsync()
    {
        string runDirectory = Path.Combine(_root, "run");
        PackFeed feed = NewFeed([9, 9, 9]);

        TrueException failure = await Assert.ThrowsAsync<TrueException>(
            async () => await feed.GetOrCreateAsync(runDirectory, Path.Combine(_root, "unused"), TestContext.Current.CancellationToken));

        Assert.Contains("are not the assemblies the build produced", failure.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(Path.Combine(runDirectory, "pack-feed"), "*" + PackFeed.MarkerSuffix));
    }

    [Fact]
    public async Task AFeedChangedAfterThePack_FailsTheNextReaderAsync()
    {
        string runDirectory = Path.Combine(_root, "run");
        PackFeed feed = NewFeed(_builtBytes);
        PackedFeed first = await feed.GetOrCreateAsync(runDirectory, Path.Combine(_root, "unused"), TestContext.Current.CancellationToken);
        File.Delete(first.PackagePath);
        WriteNupkg(first.PackagePath, [7, 7, 7]);

        TrueException failure = await Assert.ThrowsAsync<TrueException>(
            async () => await feed.GetOrCreateAsync(runDirectory, Path.Combine(_root, "unused"), TestContext.Current.CancellationToken));

        Assert.Contains("changed after the feed was packed", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task ThePackageAndTheMarker_AreReadOnlyAsync()
    {
        PackedFeed packed = await NewFeed(_builtBytes).GetOrCreateAsync(Path.Combine(_root, "run"), Path.Combine(_root, "unused"), TestContext.Current.CancellationToken);

        const UnixFileMode writeBits = UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;
        Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(packed.PackagePath) & writeBits);
        Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(packed.PackagePath + PackFeed.MarkerSuffix) & writeBits);
    }

    [Fact]
    public async Task WithoutARunDirectory_ThePackLandsInTheFallbackFeedAsync()
    {
        string fallback = Path.Combine(_root, "fallback");

        PackedFeed packed = await NewFeed(_builtBytes).GetOrCreateAsync(runDirectory: null, fallback, TestContext.Current.CancellationToken);

        Assert.Equal(fallback, packed.Directory);
        Assert.True(packed.PackedByThisCall);
        Assert.Equal(1, _packs);
        Assert.False(Directory.Exists(Path.Combine(_root, "run")));
    }

    [Fact]
    public async Task ANupkgWithoutAMarker_IsAHalfWrittenLeftoverAndIsPackedAgainAsync()
    {
        string feedDirectory = Path.Combine(_root, "run", "pack-feed");
        _ = Directory.CreateDirectory(feedDirectory);
        await File.WriteAllTextAsync(Path.Combine(feedDirectory, PackageFileName), "half written", TestContext.Current.CancellationToken);

        PackedFeed packed = await NewFeed(_builtBytes).GetOrCreateAsync(Path.Combine(_root, "run"), Path.Combine(_root, "unused"), TestContext.Current.CancellationToken);

        Assert.True(packed.PackedByThisCall);
        Assert.Equal(1, _packs);
    }

    [Fact]
    public void TheRunDirectoryVariable_IsTheNameTheTestHostExports() =>
        Assert.Equal("SY11A_TEST_RUN_DIR", PackFeed.RunDirectoryVariable);
}
