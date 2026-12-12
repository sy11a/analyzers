using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The error paths of the declared-read readers (#1233): the project file the pattern reader cannot load, and the run dir or sidecar file the sidecar reader
// cannot read. The sidecars are evidence the selection widens with, so every unreadable input is a case of "no evidence", never a thrown exception: the
// lenient reading skips it, the strict one is unclear (null). Every row fails on the base commit, where `DeclaredReadPatterns` and the lenient/strict
// `SidecarReader` do not exist.
public sealed class DeclaredReadErrorPathTests : IDisposable
{
    private const string Pattern = "*.side.txt";
    private const string Project = "/repo/tests/A.Tests/A.Tests.csproj";

    private readonly TempDirectory _temp = new();

    public void Dispose()
    {
        // A directory a row made unreadable must be readable again for the delete.
        Allow(_temp.Path);
        _temp.Dispose();
    }

    // Mode 000: the process may neither read nor list the path (the rows skip first where the mode means nothing).
    private static void Deny(string path)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        File.SetUnixFileMode(path, UnixFileMode.None);
    }

    // The directories of the temp root readable again, so the delete reaches what a row locked.
    private static void Allow(string root)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        foreach (string directory in Directory.EnumerateDirectories(root))
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static string ProjectWith(string items)
        => "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n" + items + "  </ItemGroup>\n</Project>\n";

    // The Include patterns of the project's own `Sy11aTestRepositoryReads` items, in the order the file holds them; other items are not reads.
    [Fact]
    public void Read_ReturnsTheIncludePatternsOfTheDeclaredItemsOnly()
    {
        string project = _temp.WriteFile(
            "P.csproj",
            ProjectWith(
                "    <Sy11aTestRepositoryReads Include=\"../a/*.json;../b/x.md\" />\n"
                + "    <Compile Include=\"Other.cs\" />\n"
                + "    <Sy11aTestRepositoryReads Include=\"$(MSBuildThisFileDirectory)../c/y.txt\" />\n"));

        IReadOnlyList<string> patterns = DeclaredReadPatterns.Read(project);

        string directory = _temp.Path + Path.DirectorySeparatorChar;
        Assert.Equal(["../a/*.json", "../b/x.md", directory + "../c/y.txt"], patterns, StringComparer.Ordinal);
    }

    // A declaration element with no Include attribute names nothing: it is skipped and the others are still read.
    [Fact]
    public void Read_SkipsADeclarationWithoutAnInclude()
    {
        string project = _temp.WriteFile(
            "P.csproj",
            ProjectWith("    <Sy11aTestRepositoryReads Update=\"../a.json\" />\n    <Sy11aTestRepositoryReads Include=\"../b.json\" />\n"));

        Assert.Equal(["../b.json"], DeclaredReadPatterns.Read(project), StringComparer.Ordinal);
    }

    // A project file that is not there, is not XML, or is a directory is no evidence: the empty list, not an exception.
    [Fact]
    public void Read_OfAProjectFileThatCannotBeLoaded_IsEmpty()
    {
        string notXml = _temp.WriteFile("Broken.csproj", "<Project><ItemGroup>");
        string directory = _temp.Combine("Folder.csproj");
        _ = Directory.CreateDirectory(directory);

        Assert.Empty(DeclaredReadPatterns.Read(_temp.Combine("Missing.csproj")));
        Assert.Empty(DeclaredReadPatterns.Read(notXml));
        Assert.Empty(DeclaredReadPatterns.Read(directory));
    }

    // A project file the process may not read (mode 000) is an UnauthorizedAccessException: the empty list. A privileged process reads it anyway.
    [Fact]
    public void Read_OfAnUnreadableProjectFile_IsEmpty()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "File modes are a Unix notion.");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "A privileged process reads a mode 000 file.");
        string project = _temp.WriteFile("Locked.csproj", ProjectWith("    <Sy11aTestRepositoryReads Include=\"../a.json\" />\n"));
        Deny(project);

        Assert.Empty(DeclaredReadPatterns.Read(project));
    }

    // A run dir the process may not list: the lenient reading is an empty map, the strict one is unclear.
    [Fact]
    public void AnUnlistableRunDirectory_IsEmptyWhenLenientAndUnclearWhenStrict()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "File modes are a Unix notion.");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "A privileged process lists a mode 000 directory.");
        string runDir = _temp.Combine("locked");
        _ = _temp.WriteFile("locked/a.side.txt", Project + "\n/repo/one\n");
        Deny(runDir);

        Assert.Empty(SidecarReader.ReadLenient(runDir, Pattern));
        Assert.Null(SidecarReader.ReadStrict(runDir, Pattern));
    }

    // A run dir that is a file, not a directory: whatever the platform raises for it (an IOException), it is no evidence, never a throw.
    [Fact]
    public void ARunDirectoryThatIsAFile_IsNoEvidence()
    {
        string file = _temp.WriteFile("notadir", "x");

        Assert.Empty(SidecarReader.ReadLenient(file, Pattern));
        IReadOnlyDictionary<string, IReadOnlySet<string>>? strict = SidecarReader.ReadStrict(file, Pattern);
        Assert.True(strict is null || strict.Count is 0);
    }

    // A sidecar the process may not read: the lenient reading skips it and keeps the readable one, the strict reading is unclear.
    [Fact]
    public void AnUnreadableSidecarFile_IsSkippedWhenLenientAndUnclearWhenStrict()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "File modes are a Unix notion.");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "A privileged process reads a mode 000 file.");
        _ = _temp.WriteFile("a.side.txt", Project + "\n/repo/one\n");
        string locked = _temp.WriteFile("b.side.txt", "/repo/tests/B.Tests/B.Tests.csproj\n/repo/two\n");
        Deny(locked);

        (string project, IReadOnlySet<string> payload) = Assert.Single(SidecarReader.ReadLenient(_temp.Path, Pattern));

        Assert.Equal(Project, project);
        Assert.Equal(["/repo/one"], payload, StringComparer.Ordinal);
        Assert.Null(SidecarReader.ReadStrict(_temp.Path, Pattern));
    }

    // A run dir that is a symbolic link to itself (ELOOP, an IOException other than "not found"): no evidence, never a throw.
    [Fact]
    public void ARunDirectoryThatIsALinkLoop_IsEmptyWhenLenientAndUnclearWhenStrict()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Symbolic links need Linux (Windows needs a privilege).");
        string loop = _temp.Combine("loop");
        _ = File.CreateSymbolicLink(loop, loop);

        Assert.Empty(SidecarReader.ReadLenient(loop, Pattern));
        Assert.Null(SidecarReader.ReadStrict(loop, Pattern));
    }

    // A sidecar that is a dangling link lists but cannot be opened (a FileNotFoundException, an IOException): the lenient reading skips it, the strict one is
    // unclear.
    [Fact]
    public void ADanglingSidecarLink_IsSkippedWhenLenientAndUnclearWhenStrict()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Symbolic links need Linux (Windows needs a privilege).");
        _ = _temp.WriteFile("a.side.txt", Project + "\n/repo/one\n");
        _ = File.CreateSymbolicLink(_temp.Combine("b.side.txt"), _temp.Combine("nowhere.txt"));

        (string project, IReadOnlySet<string> payload) = Assert.Single(SidecarReader.ReadLenient(_temp.Path, Pattern));

        Assert.Equal(Project, project);
        Assert.Equal(["/repo/one"], payload, StringComparer.Ordinal);
        Assert.Null(SidecarReader.ReadStrict(_temp.Path, Pattern));
    }
}
