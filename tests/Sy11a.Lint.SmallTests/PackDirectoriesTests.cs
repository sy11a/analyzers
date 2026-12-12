using Sy11a.Lint.EndToEndTests;

namespace Sy11a.Lint.SmallTests;

// #1051: the reset between two pack attempts of the packed-tool fixture.
public sealed class PackDirectoriesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pack-dirs-" + Guid.NewGuid().ToString("N"));

    public PackDirectoriesTests() => _ = Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Reset_RemovesExistingDirectoriesWithTheirContents()
    {
        string feed = Path.Combine(_root, "feed");
        string nested = Path.Combine(_root, "install", "deep");
        _ = Directory.CreateDirectory(feed);
        _ = Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(feed, "a.nupkg"), "x");
        File.WriteAllText(Path.Combine(nested, "b.txt"), "y");

        PackDirectories.Reset([feed, Path.Combine(_root, "install")], []);

        Assert.False(Directory.Exists(feed));
        Assert.False(Directory.Exists(Path.Combine(_root, "install")));
    }

    [Fact]
    public void Reset_WithAMissingDirectory_IsNoError()
    {
        string missing = Path.Combine(_root, "never-created");

        PackDirectories.Reset([missing], []);

        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public void Reset_RecreatesTheRecreateListEmpty()
    {
        string feed = Path.Combine(_root, "feed");
        string packages = Path.Combine(_root, "home", ".nuget", "packages");
        _ = Directory.CreateDirectory(feed);
        File.WriteAllText(Path.Combine(feed, "a.nupkg"), "x");

        PackDirectories.Reset([feed, packages], [feed, packages]);

        Assert.True(Directory.Exists(feed));
        Assert.Empty(Directory.GetFileSystemEntries(feed));
        Assert.True(Directory.Exists(packages));
        Assert.Empty(Directory.GetFileSystemEntries(packages));
    }
}
