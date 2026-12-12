using System.IO.Compression;
using System.Security.Cryptography;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The run-scoped analyzer feed (#1128). <c>sy11a-test</c> exports the run directory as <c>SY11A_TEST_RUN_DIR</c> to every
/// test process; the first process of the run that needs the package packs it into <c>&lt;run dir&gt;/pack-feed</c> under
/// the cross-process <see cref="PackLock"/> and the later ones find it ready. With the variable unset (a plain
/// <c>dotnet test</c>) the caller's own temp feed is packed instead, which is the per-process behaviour of before.
/// </summary>
/// <remarks>
/// The feed is ready when <c>&lt;nupkg&gt;.sha256</c> exists: it is written after the nupkg is complete and closed, and
/// holds the SHA-256 of every analyzer assembly of this repository inside the nupkg (the package ships them under
/// <c>analyzers/dotnet/cs</c>; Sy11a.Analyzers itself carries no build output). The assembly bytes are hashed, not the
/// zip, because the zip carries timestamps. After the pack those hashes must equal the hashes of the assemblies the
/// build produced; every later reader re-hashes the assemblies in the nupkg against the marker. The nupkg and the marker are then read-only, so a test
/// that restores from the feed cannot change it. Nothing polls: the lock is the wait.
/// </remarks>
internal sealed class PackFeed
{
    internal const string RunDirectoryVariable = "SY11A_TEST_RUN_DIR";

    internal const string FeedFolderName = "pack-feed";

    internal const string MarkerSuffix = ".sha256";

    private const string PackagePattern = "Sy11a.Analyzers.*.nupkg";

    // The project folder under src and the assembly name are the same text. `dotnet pack` builds Release (PackRelease).
    private static readonly string[] _analyzerAssemblies =
    [
        "Sy11a.Analyzers.Architecture",
        "Sy11a.Analyzers.Policy",
        "Sy11a.Analyzers.Suppressors",
        "Sy11a.Analyzers.TestGate",
        "Sy11a.Metrics",
    ];

    private readonly Func<string, CancellationToken, Task> _pack;

    private readonly string _sourceRoot;

    /// <param name="pack">Packs Sy11a.Analyzers into the folder it is given; fails the test when the pack fails.</param>
    /// <param name="sourceRoot">The repository's <c>src</c> folder, whose <c>bin/Release/netstandard2.0</c> folders hold the assemblies the build produced.</param>
    internal PackFeed(Func<string, CancellationToken, Task> pack, string sourceRoot)
    {
        _pack = pack;
        _sourceRoot = sourceRoot;
    }

    /// <summary>
    /// The run directory the test host exported, or <see langword="null"/> when this process runs outside a
    /// <c>sy11a-test</c> run. An empty value counts as unset.
    /// </summary>
    internal static string? RunDirectoryFromEnvironment()
    {
        string? value = Environment.GetEnvironmentVariable(RunDirectoryVariable);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>
    /// The feed of the repository at <paramref name="repositoryRoot"/>, packed by <paramref name="pack"/> and verified against the
    /// assemblies under its <c>src</c> folder.
    /// </summary>
    internal static PackFeed ForRepository(string repositoryRoot, Func<string, CancellationToken, Task> pack) =>
        new(pack, Path.Combine(repositoryRoot, "src"));

    /// <summary>
    /// The feed of the run (<paramref name="runDirectory"/> is set) or <paramref name="fallbackFeedDirectory"/>
    /// (it is <see langword="null"/>), packed once and verified.
    /// </summary>
    internal async Task<PackedFeed> GetOrCreateAsync(string? runDirectory, string fallbackFeedDirectory, CancellationToken cancellationToken)
    {
        string feedDirectory = runDirectory is null ? fallbackFeedDirectory : Path.Combine(runDirectory, FeedFolderName);
        _ = Directory.CreateDirectory(feedDirectory);

        using (await PackLock.AcquireAsync(cancellationToken))
        {
            if (FindReadyPackage(feedDirectory) is { } ready)
            {
                return Verify(feedDirectory, ready);
            }

            // No marker: nothing in the folder was ever announced as ready, so a nupkg without one is a
            // half-written leftover of a process that died, and a fresh pack replaces it.
            foreach (string leftover in Directory.GetFiles(feedDirectory, PackagePattern))
            {
                File.Delete(leftover);
            }

            await _pack(feedDirectory, cancellationToken);
            string packagePath = Assert.Single(Directory.GetFiles(feedDirectory, PackagePattern));
            string packed = HashAnalyzersInPackage(packagePath);
            string built = HashBuiltAnalyzers();
            Assert.True(
                string.Equals(packed, built, StringComparison.Ordinal),
                $"the analyzer assemblies in {packagePath} are not the assemblies the build produced:{Environment.NewLine}packed:{Environment.NewLine}{packed}{Environment.NewLine}built:{Environment.NewLine}{built}");

            // The marker comes last: a reader that sees it knows the nupkg is complete.
            string markerPath = packagePath + MarkerSuffix;
            await File.WriteAllTextAsync(markerPath, packed, cancellationToken);
            MakeReadOnly(packagePath);
            MakeReadOnly(markerPath);
            return new PackedFeed(feedDirectory, packagePath, VersionOf(packagePath), packed, PackedByThisCall: true);
        }
    }

    private static string? FindReadyPackage(string feedDirectory)
    {
        foreach (string package in Directory.GetFiles(feedDirectory, PackagePattern))
        {
            if (File.Exists(package + MarkerSuffix))
            {
                return package;
            }
        }

        return null;
    }

    private static PackedFeed Verify(string feedDirectory, string packagePath)
    {
        string expected = File.ReadAllText(packagePath + MarkerSuffix).Trim();
        string actual = HashAnalyzersInPackage(packagePath);
        Assert.True(
            string.Equals(expected, actual, StringComparison.Ordinal),
            $"the analyzer assemblies in {packagePath} changed after the feed was packed:{Environment.NewLine}now:{Environment.NewLine}{actual}{Environment.NewLine}marker:{Environment.NewLine}{expected}");
        return new PackedFeed(feedDirectory, packagePath, VersionOf(packagePath), actual, PackedByThisCall: false);
    }

    private static string VersionOf(string packagePath) =>
        Path.GetFileNameWithoutExtension(packagePath)["Sy11a.Analyzers.".Length..];

    private static string HashAnalyzersInPackage(string packagePath)
    {
        using ZipArchive archive = ZipFile.OpenRead(packagePath);
        List<string> lines = [];
        foreach (string name in _analyzerAssemblies)
        {
            // By the path under analyzers/: since #1368 Sy11a.Metrics.dll also ships in buildTransitive, next to the task.
            ZipArchiveEntry entry = Assert.Single(
                archive.Entries.Where(e => string.Equals(e.FullName, "analyzers/dotnet/cs/" + name + ".dll", StringComparison.Ordinal)));
            using Stream stream = entry.Open();
            lines.Add(name + " " + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant());
        }

        return string.Join('\n', lines);
    }

    private string HashBuiltAnalyzers()
    {
        List<string> lines = [];
        foreach (string name in _analyzerAssemblies)
        {
            string path = Path.Combine(_sourceRoot, name, "bin", "Release", "netstandard2.0", name + ".dll");
            using FileStream stream = File.OpenRead(path);
            lines.Add(name + " " + Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant());
        }

        return string.Join('\n', lines);
    }

    private static void MakeReadOnly(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
    }
}
