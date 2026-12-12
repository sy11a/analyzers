using System.IO.Compression;
using System.Reflection;
using Sy11a.Lint.Tests;

namespace Sy11a.Git.Tests;

/// <summary>
/// The package of <c>sy11a-git</c> (0010): the third-party notices of the ported release-please code travel in it.
/// </summary>
public sealed class GitPackTests
{
    private const string NoticesFile = "THIRD-PARTY-NOTICES.md";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Configuration { get; } = Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key is "BuildConfiguration").Value!;

    [Fact]
    public async Task The_nupkg_carries_the_third_party_notices_at_its_rootAsync()
    {
        string output = Path.Combine(Path.GetTempPath(), "sy11a-git-pack-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(output);
        try
        {
            // The pack builds into its own artifacts folder: building into the repository's bin/obj would rewrite the
            // Sy11a.Git.dll that the CLI tests run in the same test run, and it needs no earlier build of a configuration.
            string package = await ToolPackage.PackAsync(Path.Combine(RepositoryRoot.Find(), "src", "Sy11a.Git"), "Sy11a.Git", Configuration, output, Token);
            await using ZipArchive archive = await ZipFile.OpenReadAsync(package, Token);
            Assert.NotEmpty(archive.Entries);
            Assert.Contains(archive.Entries, entry => string.Equals(entry.FullName, NoticesFile, StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }
}
