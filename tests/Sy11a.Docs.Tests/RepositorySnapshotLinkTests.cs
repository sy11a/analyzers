using Sy11a.Docs.Repository;
using Sy11a.Lint.Tests;

namespace Sy11a.Docs.Tests;

/// <summary>
/// What the gate reads of a tracked regular file when the working tree is not what the index tracked (case 0009 R-005): the checkout is
/// untrusted, so a link on the disk path, in the file or in a directory above it, never leads the read outside the repository. The tracked
/// content is read from the blob instead.
/// </summary>
public sealed class RepositorySnapshotLinkTests
{
    private const string Tracked = "TRACKED CONTENT\n";
    private const string Secret = "SECRET";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<string> ReadAsync(GitFixture fixture, string path)
    {
        RepositorySnapshot snapshot = await fixture.SnapshotAsync();
        Assert.True(snapshot.TryGetEntry(path, out IndexEntry? entry));
        return await snapshot.ReadTextAsync(entry, Token);
    }

    // Tracks the path with the tracked content, lets the test change the disk (with a directory outside the repository at hand), and reads the path.
    private static async Task<string> ReadAfterAsync(string path, Action<GitFixture, TempDirectory> alterDisk)
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        using TempDirectory outside = new();
        await fixture.TrackAllAsync(path + "=" + Tracked);
        alterDisk(fixture, outside);

        return await ReadAsync(fixture, path);
    }

    [Fact]
    public async Task ARegularFileOfTheWorkingTreeIsReadFromTheWorkingTreeAsync()
    {
        string read = await ReadAfterAsync("docs/page.md", (fixture, _) => fixture.Write("docs/page.md", "EDITED ON DISK"));

        Assert.Equal("EDITED ON DISK", read);
    }

    [Fact]
    public async Task AFileReplacedByALinkToAFileOutsideTheRepositoryIsReadFromTheBlobAsync()
    {
        string read = await ReadAfterAsync("docs/page.md", (fixture, outside) => TestLinks.ReplaceFileWithLink(Path.Combine(fixture.Root, "docs", "page.md"), outside.WriteFile("secret.txt", Secret)));

        Assert.Equal(Tracked, read);
    }

    [Fact]
    public async Task AFileReplacedByADanglingLinkIsReadFromTheBlobAsync()
    {
        string read = await ReadAfterAsync("page.md", (fixture, outside) => TestLinks.ReplaceFileWithLink(Path.Combine(fixture.Root, "page.md"), outside.Combine("gone.txt")));

        Assert.Equal(Tracked, read);
    }

    [Fact]
    public async Task AParentDirectoryReplacedByALinkIsReadFromTheBlobAsync()
    {
        string read = await ReadAfterAsync("docs/deep/page.md", (fixture, outside) =>
        {
            _ = outside.WriteFile(Path.Combine("deep", "page.md"), Secret);
            TestLinks.ReplaceDirectoryWithLink(Path.Combine(fixture.Root, "docs"), outside.Path);
        });

        Assert.Equal(Tracked, read);
    }

    [Fact]
    public async Task ADiskPathThatIsADirectoryIsReadFromTheBlobAsync()
    {
        string read = await ReadAfterAsync("page.md", (fixture, __) =>
        {
            File.Delete(Path.Combine(fixture.Root, "page.md"));
            _ = Directory.CreateDirectory(Path.Combine(fixture.Root, "page.md"));
        });

        Assert.Equal(Tracked, read);
    }

    [Fact]
    public async Task AFileDeletedFromTheWorkingTreeIsReadFromTheBlobAsync()
    {
        string read = await ReadAfterAsync("docs/page.md", (fixture, _) => Directory.Delete(Path.Combine(fixture.Root, "docs"), recursive: true));

        Assert.Equal(Tracked, read);
    }

    [Fact]
    public async Task AnEmptiedWorkingTreeFileIsReadAsEmptyAsync()
    {
        string read = await ReadAfterAsync("page.md", (fixture, _) => fixture.Write("page.md", string.Empty));

        Assert.Equal(string.Empty, read);
    }

    [Fact]
    public async Task AnUnreadableWorkingTreeFileIsReadFromTheBlobAsync()
    {
        string read = await ReadAfterAsync("page.md", (fixture, __) =>
        {
            _ = fixture.Write("page.md", "EDITED ON DISK");
            Assert.SkipUnless(TestLinks.MakeUnreadable(Path.Combine(fixture.Root, "page.md")), "a file cannot be made unreadable here (Windows or a privileged user)");
        });

        Assert.Equal(Tracked, read);
    }

    [Fact]
    public async Task APipeInTheWorkingTreeIsReadAsEmptyWithoutHangingAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "named pipes as files are Unix");
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("page.md=" + Tracked);
        string path = Path.Combine(fixture.Root, "page.md");
        File.Delete(path);
        await MakeFifoAsync(fixture.Root, path);

        string content = await ReadAsync(fixture, "page.md").WaitAsync(TimeSpan.FromSeconds(30), TimeProvider.System, Token);

        Assert.Equal(string.Empty, content);
    }

    [Theory]
    [InlineData("a:b.md")]
    [InlineData("a\\b.md")]
    [InlineData("docs/a:b.md")]
    public async Task ATrackedNameWithAColonOrABackslashIsReadFromTheBlobAsync(string name)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a colon or a backslash is part of a file name on Linux only");
        using GitFixture fixture = await GitFixture.CreateTrackingAsync(name + "=" + Tracked);
        _ = fixture.Write(name, "EDITED ON DISK");

        Assert.Equal(Tracked, await ReadAsync(fixture, name));
    }

    // Git refuses these paths in `add` and `update-index` (verify_path), so the entry is written into .git/index by hand; git still lists it.
    [Theory]
    [InlineData("docs/./page.md", "docs/page.md")]
    [InlineData("docs//page.md", "docs/page.md")]
    [InlineData("docs/../page.md", "page.md")]
    [InlineData("../{outside}.md", "../{outside}.md")]
    public async Task AnIndexPathThatNamesNoPlaceIsReadFromTheBlobAsync(string indexPath, string diskPath)
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        string outside = "sy11a-outside-" + Guid.NewGuid().ToString("N");
        string disk = fixture.Write(diskPath.Replace("{outside}", outside, StringComparison.Ordinal), "DISK CONTENT");
        try
        {
            await fixture.WriteRawIndexEntryAsync(indexPath.Replace("{outside}", outside, StringComparison.Ordinal), Tracked);

            Assert.Equal(Tracked, await ReadAsync(fixture, indexPath.Replace("{outside}", outside, StringComparison.Ordinal)));
        }
        finally
        {
            File.Delete(disk);
        }
    }

    [Fact]
    public async Task ARootedIndexPathIsReadFromTheBlobAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a rooted path with a leading slash is Unix");
        using GitFixture fixture = await GitFixture.CreateAsync();
        using TempDirectory outside = new();
        string disk = outside.WriteFile("page.md", "DISK CONTENT");
        await fixture.WriteRawIndexEntryAsync(disk, Tracked);

        Assert.Equal(Tracked, await ReadAsync(fixture, disk));
    }

    private static async Task MakeFifoAsync(string workingDirectory, string path)
    {
        try
        {
            System.Diagnostics.ProcessStartInfo startInfo = ChildProcess.StartInfo("mkfifo", workingDirectory, [path]);
            (int exitCode, _, string error) = await ChildProcess.RunToEndAsync(startInfo, "mkfifo", TierTimeout.CommandBound, Token);
            Assert.SkipWhen(exitCode is not 0, "mkfifo failed: " + error);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Assert.Skip("mkfifo is not available: " + ex.Message);
        }
    }
}
