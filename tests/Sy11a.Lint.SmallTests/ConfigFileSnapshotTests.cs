using System.Collections;
using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

// Per issue #572: the snapshot decodes the bytes the trust check hashed, and the
// bypass file cache serves those lines instead of re-reading the disk.
public sealed class ConfigFileSnapshotTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-snapshot-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    public static TheoryData<string, string> Contents
    {
        get
        {
            return new()
            {
                { "Utf8Bom", "EFBBBF610A62" },
                { "Crlf", "610D0A620D0A63" },
                { "LoneCr", "610D620D63" },
                { "TrailingNewline", "610A620A" },
                { "NoTrailingNewline", "610A62" },
                { "Empty", string.Empty },
                { "Utf16LeBom", "FFFE61000A006200" },
                { "Utf16BeBom", "FEFF00610A000062" },
            };
        }
    }

    private string WriteBytes(string name, ReadOnlySpan<byte> content)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    private static CompiledProject Project(IReadOnlyList<string> files, string name = "App") =>
        new(name, "net10.0", name + ".sarif", "/repo/" + name + "/" + name + ".csproj") { ConfigFiles = files };

    [Theory]
    [MemberData(nameof(Contents))]
    public void Add_GivesTheLinesFileReadAllLinesGives(string name, string hex)
    {
        byte[] content = Convert.FromHexString(hex);
        string path = WriteBytes(name + ".editorconfig", content);
        ConfigFileSnapshot snapshot = new();

        snapshot.Add(path, content);

        Assert.True(snapshot.TryGetLines(path, out string[]? lines));
        Assert.Equal(File.ReadAllLines(path), lines);
    }

    [Theory]
    [MemberData(nameof(Contents))]
    public void Add_GivesTheTextFileReadAllTextGives(string name, string hex)
    {
        byte[] content = Convert.FromHexString(hex);
        string path = WriteBytes(name + ".editorconfig", content);
        ConfigFileSnapshot snapshot = new();

        snapshot.Add(path, content);

        Assert.True(snapshot.TryGetText(path, out string? text));
        Assert.Equal(File.ReadAllText(path), text);
    }

    [Fact]
    public void TryGetText_UnknownPath_IsFalse()
    {
        ConfigFileSnapshot snapshot = new();

        Assert.False(snapshot.TryGetText(Path.Combine(_root, "unknown"), out string? text));
        Assert.Null(text);
    }

    [Fact]
    public void Add_SamePathAgain_ReplacesTheText()
    {
        string path = Path.Combine(_root, "x.editorconfig");
        ConfigFileSnapshot snapshot = new();

        snapshot.Add(path, "old"u8.ToArray());
        snapshot.Add(path, "new1\nnew2"u8.ToArray());

        Assert.True(snapshot.TryGetText(path, out string? text));
        Assert.Equal("new1\nnew2", text);
    }

    [Fact]
    public void TryGetLines_UnknownPath_IsFalse()
    {
        ConfigFileSnapshot snapshot = new();

        Assert.False(snapshot.TryGetLines(Path.Combine(_root, "unknown"), out string[]? lines));
        Assert.Null(lines);
    }

    [Fact]
    public void Add_SamePathAgain_ReplacesTheLines()
    {
        string path = Path.Combine(_root, "x.editorconfig");
        ConfigFileSnapshot snapshot = new();

        snapshot.Add(path, "old"u8.ToArray());
        snapshot.Add(path, "new1\nnew2"u8.ToArray());

        Assert.True(snapshot.TryGetLines(path, out string[]? lines));
        Assert.Equal(["new1", "new2"], lines);
    }

    [Fact]
    public void Verify_PutsAReadableFilesLinesIntoTheSnapshot()
    {
        string path = WriteBytes(".editorconfig", "root = true\n[*]\n"u8.ToArray());
        ConfigFileSnapshot snapshot = new();

        ToolProblem? problem = ConfigFileScanTrustCheck.Verify([Project([path])], requireCompileTimeHashes: false, snapshot);

        Assert.Null(problem);
        Assert.True(snapshot.TryGetLines(path, out string[]? lines));
        Assert.Equal(["root = true", "[*]"], lines);
    }

    [Fact]
    public void Verify_AMissingFile_HasNoEntryAndStillReportsTheTrustProblem()
    {
        string present = WriteBytes("present.editorconfig", "a"u8.ToArray());
        string gone = Path.Combine(_root, "gone.editorconfig");
        ConfigFileSnapshot snapshot = new();

        ToolProblem? problem = ConfigFileScanTrustCheck.Verify([Project([present, gone])], requireCompileTimeHashes: false, snapshot);

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains(gone, problem.Message, StringComparison.Ordinal);
        Assert.False(snapshot.TryGetLines(gone, out _));
        Assert.True(snapshot.TryGetLines(present, out _));
    }

    [Fact]
    public void Verify_AFileSharedByTwoProjects_IsReadOnce()
    {
        string path = WriteBytes("shared.editorconfig", "first"u8.ToArray());
        ConfigFileSnapshot snapshot = new();
        MutatingList second = new([path], () => File.WriteAllBytes(path, "second"u8.ToArray()));

        ToolProblem? problem = ConfigFileScanTrustCheck.Verify(
            [Project([path], "One"), Project(second, "Two")],
            requireCompileTimeHashes: false,
            snapshot);

        Assert.Null(problem);
        Assert.True(second.Enumerated);
        Assert.Equal("second", File.ReadAllText(path));
        Assert.True(snapshot.TryGetLines(path, out string[]? lines));
        Assert.Equal(["first"], lines);
    }

    [Fact]
    public void AfterVerify_AFileSwappedOnDisk_IsStillServedWithTheHashedLines()
    {
        string path = WriteBytes("swap.editorconfig", "original"u8.ToArray());
        ConfigFileSnapshot snapshot = new();
        Assert.Null(ConfigFileScanTrustCheck.Verify([Project([path])], requireCompileTimeHashes: false, snapshot));

        File.WriteAllBytes(path, "swapped"u8.ToArray());

        BypassFileCache withSnapshot = new(_root, TrackedFiles.Unavailable, selfPolicy: false, snapshot);
        BypassFileCache withoutSnapshot = new(_root, TrackedFiles.Unavailable, selfPolicy: false);
        Assert.Equal(["original"], withSnapshot.GetLines(path));
        Assert.Equal(["swapped"], withoutSnapshot.GetLines(path));
    }

    [Fact]
    public void GetLines_APathNotInTheSnapshot_IsReadFromDisk()
    {
        string path = WriteBytes("other.editorconfig", "disk"u8.ToArray());

        BypassFileCache cache = new(_root, TrackedFiles.Unavailable, selfPolicy: false, new ConfigFileSnapshot());

        Assert.Equal(["disk"], cache.GetLines(path));
    }

    private sealed class MutatingList(IReadOnlyList<string> inner, Action onEnumerate) : IReadOnlyList<string>
    {
        public bool Enumerated { get; private set; }

        public int Count => inner.Count;

        public string this[int index] => inner[index];

        public IEnumerator<string> GetEnumerator()
        {
            onEnumerate();
            Enumerated = true;
            return inner.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // Per issue #591: the snapshot also holds the SHA-256 of the bytes Add received.
    [Fact]
    public void TryGetHash_IsTheLowerCaseHexSha256OfTheBytesAdd_Received()
    {
        string path = WriteBytes("hashed.editorconfig", "610D0A62"u8);
        byte[] bytes = File.ReadAllBytes(path);
        ConfigFileSnapshot snapshot = new();
        snapshot.Add(path, bytes);

        Assert.True(snapshot.TryGetHash(path, out string? hash));
        Assert.Equal(FileSha256.ComputeOrNull(path), hash);
        Assert.Equal(hash, hash.ToLowerInvariant());
    }

    [Fact]
    public void TryGetHash_FollowsTheLatestAdd_AndIsFalseForAnUnknownPath()
    {
        string path = Path.Combine(_root, "replaced.editorconfig");
        ConfigFileSnapshot snapshot = new();
        snapshot.Add(path, "first"u8.ToArray());
        snapshot.Add(path, "second"u8.ToArray());
        File.WriteAllBytes(path, "second"u8);

        Assert.True(snapshot.TryGetHash(path, out string? hash));
        Assert.Equal(FileSha256.ComputeOrNull(path), hash);
        Assert.False(snapshot.TryGetHash(Path.Combine(_root, "unknown.editorconfig"), out string? none));
        Assert.Null(none);
    }
}
