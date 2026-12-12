using Sy11a.Docs.Repository;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The paths of the git index (case 0009 R-030): an import resolved against the directory of its file, and whether a path holds a segment.
/// </summary>
public sealed class RepositoryPathsTests
{
    // The importing file, the path of its import and the path the import resolves to: "(root)" for the root itself, "(leaves)" for a path
    // that leaves the repository.
    public static TheoryData<string, string, string> Imports { get; } = new()
    {
        { "AGENTS.md", "a.md", "a.md" },
        { "AGENTS.md", "docs/a.md", "docs/a.md" },
        { "docs/AGENTS.md", "a.md", "docs/a.md" },
        { "docs/sub/x.md", "a.md", "docs/sub/a.md" },
        { "docs/x.md", "../a.md", "a.md" },
        { "a/b/x.md", "../../c.md", "c.md" },
        { "docs/x.md", "./a.md", "docs/a.md" },
        { "docs/x.md", "x/./y//a.md", "docs/x/y/a.md" },
        { "docs//x.md", "a.md", "docs/a.md" },
        { "docs/x.md", "x/../a.md", "docs/a.md" },
        { "docs/x.md", "..", "(root)" },
        { "x.md", ".", "(root)" },
        { "docs/x.md", "a~.md", "docs/a~.md" },
        // Above the root.
        { "x.md", "../a.md", "(leaves)" },
        { "docs/x.md", "../../a.md", "(leaves)" },
        { "x.md", "a/../../b.md", "(leaves)" },
        { "a/b/x.md", "../x/../../../c.md", "(leaves)" },
        // At the root of the file system, or at the home of the machine.
        { "docs/x.md", "/etc/a.md", "(leaves)" },
        { "x.md", "/a.md", "(leaves)" },
        { "docs/x.md", "~/a.md", "(leaves)" },
        { "x.md", "~", "(leaves)" },
        { "x.md", "~user/a.md", "(leaves)" },
        // A Windows-style path: a UNC path, a path rooted at a backslash, a path at a drive (rooted or relative to the drive).
        { "docs/x.md", "\\\\server\\share\\x.md", "(leaves)" },
        { "docs/x.md", "//server/share/x.md", "(leaves)" },
        { "x.md", "\\x.md", "(leaves)" },
        { "docs/x.md", "\\", "(leaves)" },
        { "docs/x.md", "C:\\x.md", "(leaves)" },
        { "docs/x.md", "C:/x.md", "(leaves)" },
        { "docs/x.md", "c:x.md", "(leaves)" },
        { "x.md", "Z:", "(leaves)" },
        { "docs/x.md", "z:../a.md", "(leaves)" },
        // A backslash anywhere: Windows takes it as a separator, so the path may climb out or name a device there.
        { "docs/x.md", "a\\b.md", "(leaves)" },
        { "docs/x.md", "a\\..\\..\\x.md", "(leaves)" },
        { "docs/x.md", "sub\\a.md", "(leaves)" },
        { "docs/x.md", "\\\\?\\C:\\x.md", "(leaves)" },
        { "docs/x.md", "\\\\.\\pipe\\x", "(leaves)" },
        { "docs/x.md", "a/b\\c.md", "(leaves)" },
        // No drive: an empty path, a digit or a letter beyond ASCII before the colon, a colon in a later segment, a letter without a colon.
        { "docs/x.md", string.Empty, "docs" },
        { "x.md", string.Empty, "(root)" },
        { "docs/x.md", "1:x", "docs/1:x" },
        { "docs/x.md", "\u00E9:x", "docs/\u00E9:x" },
        { "docs/x.md", ":x", "docs/:x" },
        { "docs/x.md", "dir/C:x", "docs/dir/C:x" },
        { "docs/x.md", "./C:x", "docs/C:x" },
        { "docs/x.md", "C", "docs/C" },
        { "docs/x.md", "CC:x", "docs/CC:x" },
    };

    // The shape of the separators ("windows": '\' and '/', "unix": '/' and '/'), the full path of an index entry, the full root, the index
    // path and whether the full path is the checked one ("full") or refused ("(refused)").
    public static TheoryData<string, string, string, string, string> FullPaths { get; } = new()
    {
        // Windows, accepted: at the root, nested, under a root that ends with a separator.
        { "windows", @"C:\repo\a.md", @"C:\repo", "a.md", "full" },
        { "windows", @"C:\repo\docs\a.md", @"C:\repo", "docs/a.md", "full" },
        { "windows", @"C:\a.md", @"C:\", "a.md", "full" },
        { "windows", "C:/repo/docs/a.md", "C:/repo/", "docs/a.md", "full" },
        // Windows, refused by the prefix: another drive, another case of the root (ordinal, fails closed), a device path, a UNC path, a
        // sibling that only begins with the letters of the root, the root itself.
        { "windows", @"D:\repo\a.md", @"C:\repo", "a.md", "(refused)" },
        { "windows", @"c:\Repo\a.md", @"C:\repo", "a.md", "(refused)" },
        { "windows", @"\\?\C:\repo\a.md", @"C:\repo", "a.md", "(refused)" },
        { "windows", @"\\server\share\a.md", @"C:\repo", "a.md", "(refused)" },
        { "windows", @"C:\repo2\a.md", @"C:\repo", "a.md", "(refused)" },
        { "windows", @"C:\repo", @"C:\repo", "a.md", "(refused)" },
        { "windows", @"C:\repo", @"C:\repo", string.Empty, "(refused)" },
        // The root plus its separator names the root itself, not a file.
        { "windows", @"C:\repo\", @"C:\repo", string.Empty, "(refused)" },
        { "windows", @"C:\", @"C:\", string.Empty, "(refused)" },
        // Windows, refused by the segments: the trailing dot or space that Windows dropped, another case of a segment.
        { "windows", @"C:\repo\a.md", @"C:\repo", "a.md.", "(refused)" },
        { "windows", @"C:\repo\a.md", @"C:\repo", "a.md ", "(refused)" },
        { "windows", @"C:\repo\docs\a.md", @"C:\repo", "docs./a.md", "(refused)" },
        { "windows", @"C:\repo\A.md", @"C:\repo", "a.md", "(refused)" },
        { "windows", @"C:\repo\docs\a.md", @"C:\repo", "a.md", "(refused)" },
        // Unix.
        { "unix", "/r/a.md", "/r", "a.md", "full" },
        { "unix", "/r/docs/a.md", "/r", "docs/a.md", "full" },
        { "unix", "/a.md", "/", "a.md", "full" },
        { "unix", "/r2/a.md", "/r", "a.md", "(refused)" },
        { "unix", "/R/a.md", "/r", "a.md", "(refused)" },
        { "unix", "/r", "/r", "a.md", "(refused)" },
        { "unix", "/", "/", string.Empty, "(refused)" },
        { "unix", "/r/", "/r", string.Empty, "(refused)" },
        { "unix", "/r/a.md.", "/r", "a.md", "(refused)" },
        { "unix", "/r/A.md", "/r", "a.md", "(refused)" },
    };

    // A path, the segments it holds and names that are no segment of it (a part of one, another case, the whole path).
    public static TheoryData<string, string[], string[]> Segments { get; } = new()
    {
        { ".claude", [".claude"], ["claude", ".Claude"] },
        { ".claude/rules/CLAUDE.md", [".claude", "rules", "CLAUDE.md"], [".claude/rules", "claude.md"] },
        { "a/.claude/agents/CLAUDE.md", ["a", ".claude", "agents"], ["a/.claude", ".claud"] },
        { "a/b/.claude", [".claude", "b"], [".claude/"] },
        { "a/.claudex/CLAUDE.md", [".claudex"], [".claude"] },
        { "a/x.claude/CLAUDE.md", ["x.claude"], [".claude"] },
        { "a/.Claude/CLAUDE.md", [".Claude"], [".claude"] },
    };

    // A path, its directory ("(root)" for the root itself) and its file name.
    public static TheoryData<string, string, string> Splits { get; } = new()
    {
        { "a.md", "(root)", "a.md" },
        { "docs/a.md", "docs", "a.md" },
        { "docs/sub/a.md", "docs/sub", "a.md" },
    };

    [Theory]
    [MemberData(nameof(Imports))]
    public void Resolve_JoinsTheDirectoryOfTheFileAndThePathOrRefusesAPathThatLeaves(string file, string path, string expected)
    {
        string? resolved = RepositoryPaths.Resolve(RepositoryPaths.DirectoryOf(file), path);

        Assert.Equal(expected, resolved switch { null => "(leaves)", "" => "(root)", _ => resolved });
    }

    [Theory]
    [MemberData(nameof(Segments))]
    public void HasSegment_ComparesWholeSegmentsOrdinally(string path, IEnumerable<string> segments, IEnumerable<string> others)
    {
        Assert.All(segments, segment => Assert.True(RepositoryPaths.HasSegment(path, segment), segment));
        Assert.All(others, other => Assert.False(RepositoryPaths.HasSegment(path, other), other));
    }

    [Theory]
    [MemberData(nameof(Splits))]
    public void DirectoryOfAndFileNameSplitThePath(string path, string directory, string name)
    {
        string directoryOf = RepositoryPaths.DirectoryOf(path);
        string[] parts = [directoryOf.Length is 0 ? "(root)" : directoryOf, RepositoryPaths.FileName(path)];

        Assert.Equal([directory, name], parts, StringComparer.Ordinal);
    }

    [Theory]
    [MemberData(nameof(FullPaths))]
    public void CheckedFullPath_GivesTheFullPathOnlyWhenItNamesTheIndexPathUnderTheRoot(string shape, string full, string root, string indexPath, string expected)
    {
        char separator = shape is "windows" ? '\\' : '/';

        string? checkedPath = RepositoryPaths.CheckedFullPath(full, root, indexPath, separator, '/');

        Assert.Equal(expected is "full" ? full : null, checkedPath);
    }

    // The argument of CheckedFullPath that is null.
    [Theory]
    [InlineData("full")]
    [InlineData("root")]
    [InlineData("index")]
    public void CheckedFullPath_RefusesANullArgument(string argument)
    {
        Action call = argument switch
        {
            "full" => () => RepositoryPaths.CheckedFullPath(null!, "/r", "a.md", '/', '/'),
            "root" => () => RepositoryPaths.CheckedFullPath("/r/a.md", null!, "a.md", '/', '/'),
            _ => () => RepositoryPaths.CheckedFullPath("/r/a.md", "/r", null!, '/', '/'),
        };

        _ = Assert.Throws<ArgumentNullException>(call);
    }

    // The argument that is null: the directory or the path of Resolve, the path or the segment of HasSegment.
    [Theory]
    [InlineData("directory")]
    [InlineData("import")]
    [InlineData("path")]
    [InlineData("segment")]
    public void ANullArgumentIsRefused(string argument)
    {
        Action call = argument switch
        {
            "directory" => () => RepositoryPaths.Resolve(null!, "a"),
            "import" => () => RepositoryPaths.Resolve("a", null!),
            "path" => () => RepositoryPaths.HasSegment(null!, "a"),
            _ => () => RepositoryPaths.HasSegment("a", null!),
        };

        _ = Assert.Throws<ArgumentNullException>(call);
    }
}
