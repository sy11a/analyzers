namespace Sy11a.Gate.Tests;

/// <summary>
/// #1369 S4-2b (F4): <see cref="ToolRunOutput.CopyBack"/>, the copy of a sandboxed step's output folder back to the host. The
/// host directory is reset first, so no file of an earlier step survives; then the folder's top-level regular files are
/// copied. The step's code wrote the folder, so nothing in it is followed: a link (to a file, to a folder, dangling), a
/// subfolder, or a source that is itself a link or a file is the refusal, and then nothing is copied, so the host directory a
/// reader reads is empty, never partial. The FIFO row needs mkfifo, a process: it lives in Sy11a.Gate.ProcessTests
/// (ToolRunOutputFifoTests). Vacuity: on 9033bcc4f ToolRunOutput does not exist (the class does not compile).
/// </summary>
public sealed class ToolRunOutputTests : IDisposable
{
    private const string Step = "the graph read";

    private readonly TempDirectory _root = new();

    public void Dispose() => _root.Dispose();

    private string Source => _root.Combine("run", "graph");

    private string Host => _root.Combine("host", "graph");

    // The source folder with two regular files, and the host directory with a stale file of an earlier step.
    private void ArrangeOutputAndAStaleHostFile()
    {
        _ = _root.WriteFile(Path.Combine("run", "graph", "a.ref.txt"), "/repo/A.csproj\n");
        _ = _root.WriteFile(Path.Combine("run", "graph", "a.test.txt"), "project=/repo/A.csproj\n");
        _ = _root.WriteFile(Path.Combine("host", "graph", "stale.ref.txt"), "/repo/Stale.csproj\n");
    }

    // The refusal of the kind check names the step and the path and says what the path is; the host directory is empty.
    private void AssertRefusedWithAnEmptyHost(string? refusal, string path, string kind)
    {
        AssertRefusalAndAnEmptyHost(
            $"{Step} wrote a link or a folder into its output: {path} is {kind}; the host copies back regular files only (decision 0009, #1369)",
            refusal);
    }

    // The refusal is exactly `expected`, and the host directory is there and empty: no stale file of an earlier step and no
    // file of this one, whether it was copied before the refusal or not.
    private void AssertRefusalAndAnEmptyHost(string expected, string? refusal)
    {
        Assert.Equal(expected, refusal, StringComparer.Ordinal);
        Assert.True(Directory.Exists(Host), "the host directory was not reset");
        Assert.Empty(Directory.EnumerateFileSystemEntries(Host));
    }

    // The regular files are copied with their content, and the stale host file is gone (the reset). Vacuity: the type is new.
    [Fact]
    public void CopyBack_CopiesTheTopLevelRegularFiles_AndResetsTheHostDirectoryFirst()
    {
        ArrangeOutputAndAStaleHostFile();

        string? refusal = ToolRunOutput.CopyBack(Source, Host, Step);

        Assert.Null(refusal);
        Assert.Equal(["a.ref.txt", "a.test.txt"], Directory.EnumerateFileSystemEntries(Host).Select(e => Path.GetFileName(e)).Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal("/repo/A.csproj\n", File.ReadAllText(Path.Combine(Host, "a.ref.txt")), StringComparer.Ordinal);
        Assert.Equal("project=/repo/A.csproj\n", File.ReadAllText(Path.Combine(Host, "a.test.txt")), StringComparer.Ordinal);
    }

    // A source the step did not write is no refusal: nothing is copied, and the host directory is reset to an empty one (the
    // reader meets its own failure there).
    [Fact]
    public void CopyBack_AMissingSource_IsNoRefusal_AndLeavesTheHostDirectoryEmpty()
    {
        _ = _root.WriteFile(Path.Combine("host", "graph", "stale.ref.txt"), "/repo/Stale.csproj\n");

        string? refusal = ToolRunOutput.CopyBack(Source, Host, Step);

        Assert.Null(refusal);
        Assert.True(Directory.Exists(Host));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Host));
    }

    // An entry that is not a regular file - a link to a file outside, a link to a folder, a dangling link or a subfolder - is
    // the refusal, judged before any copy: the regular files beside it are not copied either, and the stale file is gone.
    [Theory]
    [InlineData("file-link", "a symbolic link")]
    [InlineData("folder-link", "a symbolic link")]
    [InlineData("dangling-link", "a symbolic link")]
    [InlineData("folder", "a directory")]
    public void CopyBack_AnEntryThatIsNotARegularFile_IsRefused_AndNothingIsCopied(string entry, string kind)
    {
        ArrangeOutputAndAStaleHostFile();
        string outside = _root.WriteFile(Path.Combine("outside", "passwd"), "root:x:0:0\n");
        string planted = Path.Combine(Source, "x.test.txt");
        _ = entry switch
        {
            "file-link" => File.CreateSymbolicLink(planted, outside),
            "folder-link" => Directory.CreateSymbolicLink(planted, Path.GetDirectoryName(outside)!),
            "dangling-link" => File.CreateSymbolicLink(planted, Path.Combine(_root.Path, "nowhere")),
            _ => Directory.CreateDirectory(planted),
        };

        string? refusal = ToolRunOutput.CopyBack(Source, Host, Step);

        AssertRefusedWithAnEmptyHost(refusal, planted, kind);
        Assert.Equal("root:x:0:0\n", File.ReadAllText(outside), StringComparer.Ordinal);
    }

    // The source folder itself is judged without following it: a link to a folder of regular files, or a regular file, is the
    // refusal, and nothing is copied.
    [Theory]
    [InlineData("link", "a symbolic link")]
    [InlineData("file", "a regular file")]
    public void CopyBack_ASourceThatIsNotADirectory_IsRefused_AndNothingIsCopied(string shape, string kind)
    {
        string elsewhere = _root.Combine("elsewhere");
        _ = _root.WriteFile(Path.Combine("elsewhere", "a.ref.txt"), "/repo/A.csproj\n");
        if (shape is "link")
        {
            _ = Directory.CreateDirectory(_root.Combine("run"));
            _ = Directory.CreateSymbolicLink(Source, elsewhere);
        }
        else
        {
            _ = _root.WriteFile(Path.Combine("run", "graph"), "not a folder");
        }

        string? refusal = ToolRunOutput.CopyBack(Source, Host, Step);

        AssertRefusedWithAnEmptyHost(refusal, Source, kind);
    }

    // #1369 S4-2b review minor 1: an entry that passes the kind check (a regular file by lstat) but that the link-safe read
    // refuses - a file with a second hard link (its other name outside the output), or a sparse file one byte past the
    // 512 MiB bound of one copied file (its length set, nothing written) - is the "left ... in its output" refusal with the
    // read's reason. The regular files beside it are not left in the host directory, copied before the refusal or not, the
    // stale file is gone, and the other name keeps its content. Linux only (the link-safe read). Vacuity: on 856b93a5e the
    // entry was copied with File.Copy (the hard-linked file's content reached the host, the sparse file was copied whole).
    [Theory]
    [InlineData("hard-link", "it has more than one hard link")]
    [InlineData("past-the-bound", "it is past the 536870912-byte bound of the read")]
    public void CopyBack_AFileTheLinkSafeReadRefuses_IsTheLeftInItsOutputRefusal_AndTheHostStaysEmpty(string entry, string reason)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the link-safe read is Linux's");
        ArrangeOutputAndAStaleHostFile();
        string outside = _root.WriteFile(Path.Combine("outside", "secret.ref.txt"), "/repo/Secret.csproj\n");
        string planted = Path.Combine(Source, "x.ref.txt");
        if (entry is "hard-link")
        {
            SpecialFiles.HardLink(outside, planted);
        }
        else
        {
            using FileStream sparse = new(planted, FileMode.CreateNew, FileAccess.Write);
            sparse.SetLength((512L * 1024 * 1024) + 1);
        }

        string? refusal = ToolRunOutput.CopyBack(Source, Host, Step);

        AssertRefusalAndAnEmptyHost($"{Step} left {planted} in its output, which the host does not copy back: {reason} (decision 0009, #1369)", refusal);
        Assert.Equal("/repo/Secret.csproj\n", File.ReadAllText(outside), StringComparer.Ordinal);
    }

    // The off-Linux kind check (PortableKind, the BCL's view; it runs on Linux too): a missing path is no refusal; a file is
    // accepted as an entry and is "a regular file" as the source folder; a directory the other way round; a link - to a file
    // or to a directory - is "a symbolic link" either way, never followed. Vacuity: on 36c524362 PortableKind is private
    // (the row does not compile).
    [Theory]
    [InlineData("missing", false, null)]
    [InlineData("missing", true, null)]
    [InlineData("file", false, null)]
    [InlineData("file", true, "a regular file")]
    [InlineData("directory", true, null)]
    [InlineData("directory", false, "a directory")]
    [InlineData("file-link", false, "a symbolic link")]
    [InlineData("file-link", true, "a symbolic link")]
    [InlineData("directory-link", false, "a symbolic link")]
    [InlineData("directory-link", true, "a symbolic link")]
    public void PortableKind_AnswersTheBclKindOfThePath(string shape, bool allowDirectory, string? expected)
    {
        string file = _root.WriteFile(Path.Combine("kinds", "file.txt"), "x");
        string directory = Directory.CreateDirectory(_root.Combine("kinds", "directory")).FullName;
        string path = _root.Combine("kinds", shape);
        if (shape is "file-link")
        {
            _ = File.CreateSymbolicLink(path, file);
        }
        else if (shape is "directory-link")
        {
            _ = Directory.CreateSymbolicLink(path, directory);
        }

        string probed = shape switch
        {
            "file" => file,
            "directory" => directory,
            _ => path,
        };

        Assert.Equal(expected, ToolRunOutput.PortableKind(probed, allowDirectory), StringComparer.Ordinal);
    }

    // The three arguments are required.
    [Theory]
    [InlineData("source")]
    [InlineData("host")]
    [InlineData("step")]
    public void CopyBack_AWhitespaceArgument_IsRefused(string blank)
    {
        _ = Assert.Throws<ArgumentException>(() => ToolRunOutput.CopyBack(
            blank is "source" ? " " : Source,
            blank is "host" ? " " : Host,
            blank is "step" ? " " : Step));
    }
}
