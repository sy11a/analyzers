namespace Sy11a.Lint.SmallTests;

public sealed class PrivateHttpCacheTests : IDisposable
{
    private static readonly DateTime _now = new(2026, 10, 19, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-http-cache-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Root_WithAnAbsoluteXdgCacheHome_IsUnderIt()
        => Assert.Equal(Path.Combine("/xdg/cache", "sy11a-test-http"), PrivateHttpCache.Root("/xdg/cache", "/home/someone"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("relative/cache")]
    public void Root_WithoutAnAbsoluteXdgCacheHome_IsUnderTheHomeCache(string? xdgCacheHome)
        => Assert.Equal(Path.Combine("/home/someone", ".cache", "sy11a-test-http"), PrivateHttpCache.Root(xdgCacheHome, "/home/someone"));

    [Fact]
    public void Root_IsNeverUnderTheTempPath()
        => Assert.False(PrivateHttpCache.Root(xdgCacheHome: null, "/home/someone").StartsWith(Path.GetTempPath(), StringComparison.Ordinal));

    [Fact]
    public void Sweep_RemovesAFolderOlderThanADay()
    {
        string stale = Folder("4242-stale", _now - TimeSpan.FromDays(1) - TimeSpan.FromMinutes(1));

        PrivateHttpCache.Sweep(_root, _now);

        Assert.False(Directory.Exists(stale));
    }

    [Fact]
    public void Sweep_KeepsAFolderYoungerThanADay()
    {
        string fresh = Folder("4242-fresh", _now - TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1));

        PrivateHttpCache.Sweep(_root, _now);

        Assert.True(Directory.Exists(fresh));
    }

    [Fact]
    public void Create_SweepsTheRootAndMakesANewFolderNamedForTheProcess()
    {
        string stale = Folder("1-stale", _now - TimeSpan.FromDays(2));
        string fresh = Folder("2-fresh", _now - TimeSpan.FromHours(1));

        string folder = PrivateHttpCache.Create(_root, 4242, _now);

        Assert.False(Directory.Exists(stale));
        Assert.True(Directory.Exists(fresh));
        Assert.True(Directory.Exists(folder));
        Assert.Equal(_root, Path.GetDirectoryName(folder));
        Assert.StartsWith("4242-", Path.GetFileName(folder), StringComparison.Ordinal);
    }

    [Fact]
    public void Create_CreatesAMissingRoot()
    {
        string root = Path.Combine(_root, "not-yet", "sy11a-test-http");

        string folder = PrivateHttpCache.Create(root, 4242, _now);

        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public void Create_TwiceInOneProcess_MakesTwoFolders()
        => Assert.NotEqual(PrivateHttpCache.Create(_root, 4242, _now), PrivateHttpCache.Create(_root, 4242, _now), StringComparer.Ordinal);

    [Fact]
    public void Delete_RemovesTheProcessFolderWithItsContents()
    {
        string folder = PrivateHttpCache.Create(_root, 4242, _now);
        string entry = Path.Combine(folder, "v3", "nuget.org");
        _ = Directory.CreateDirectory(entry);
        File.WriteAllText(Path.Combine(entry, "list_xunit.dat"), "cached");

        PrivateHttpCache.Delete(folder);

        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void Delete_OfAFolderThatIsGone_DoesNotThrow()
    {
        string folder = Path.Combine(_root, "4242-gone");

        PrivateHttpCache.Delete(folder);

        Assert.False(Directory.Exists(folder));
    }

    private string Folder(string name, DateTime lastWriteUtc)
    {
        string folder = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        Directory.SetLastWriteTimeUtc(folder, lastWriteUtc);
        return folder;
    }
}
