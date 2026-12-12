using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The reader of the `.reads.txt` files (#1233): the lenient reading of the shared sidecar shape. The declared reads only ever ADD a project to a
// selection, so the evaluations of one project are UNITED, and a file that cannot be read is skipped. Every row fails on the base commit, where
// `ReadsReader` does not exist.
public sealed class ReadsReaderTests : IDisposable
{
    private const string Project = "/repo/tests/A.Tests/A.Tests.csproj";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private IReadOnlyDictionary<string, IReadOnlySet<string>> Read() => ReadsReader.Read(_temp.Path);

    [Fact]
    public void Read_MapsTheFirstLineToTheDeclaredReadsOnTheOtherLines()
    {
        _ = _temp.WriteFile("a.reads.txt", Project + "\n/repo/catalog/rules.json\n/repo/global.json\n");

        (string project, IReadOnlySet<string> reads) = Assert.Single(Read());

        Assert.Equal(Project, project);
        Assert.Equal(["/repo/catalog/rules.json", "/repo/global.json"], reads.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    // A project that declares nothing still has its evidence: an entry with an empty set.
    [Fact]
    public void Read_AProjectOnlyFile_HasAnEmptyEntry()
    {
        _ = _temp.WriteFile("a.reads.txt", Project + "\n");

        (string project, IReadOnlySet<string> reads) = Assert.Single(Read());

        Assert.Equal(Project, project);
        Assert.Empty(reads);
    }

    // A multi-targeted project writes one file per target framework: the declarations are united.
    [Fact]
    public void Read_TwoEvaluationsOfOneProject_AreUnited()
    {
        _ = _temp.WriteFile("a.reads.txt", Project + "\n/repo/catalog/rules.json\n/repo/global.json");
        _ = _temp.WriteFile("b.reads.txt", Project + "\n/repo/catalog/rules.json\n/repo/Directory.Packages.props");

        (_, IReadOnlySet<string> reads) = Assert.Single(Read());

        Assert.Equal(
            ["/repo/Directory.Packages.props", "/repo/catalog/rules.json", "/repo/global.json"],
            reads.Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    [Fact]
    public void Read_DuplicateLinesCollapse()
    {
        _ = _temp.WriteFile("a.reads.txt", Project + "\n/repo/global.json\n/repo/global.json\n /repo/global.json \n");

        (_, IReadOnlySet<string> reads) = Assert.Single(Read());

        Assert.Equal(["/repo/global.json"], reads.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void Read_BlankAndWhitespaceLinesAreSkipped()
    {
        _ = _temp.WriteFile("a.reads.txt", "  " + Project + " \n\n/repo/global.json\n   \n\t\n");

        (string project, IReadOnlySet<string> reads) = Assert.Single(Read());

        Assert.Equal(Project, project);
        Assert.Equal(["/repo/global.json"], reads.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    // A path with `./` and `..` segments folds to one key with the plain spelling.
    [Fact]
    public void Read_DotAndDotDotSegmentsFoldToOneKey()
    {
        _ = _temp.WriteFile("a.reads.txt", Project + "\n/repo/./catalog/rules.json\n/repo/src/../catalog/rules.json\n/repo/catalog/rules.json\n");

        (_, IReadOnlySet<string> reads) = Assert.Single(Read());

        Assert.Equal(["/repo/catalog/rules.json"], reads.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    // An empty file, or one whose first line is blank, names no project: it is skipped, the other files are read.
    [Fact]
    public void Read_AnEmptyFileAndABlankFirstLine_AreSkipped()
    {
        _ = _temp.WriteFile("empty.reads.txt", string.Empty);
        _ = _temp.WriteFile("blank.reads.txt", "\n/repo/global.json\n");
        _ = _temp.WriteFile("a.reads.txt", Project + "\n/repo/global.json\n");

        (string project, _) = Assert.Single(Read());

        Assert.Equal(Project, project);
    }

    // A file that cannot be read is skipped (the project then proves no read): the readable files are still read.
    [Fact]
    public void Read_AnUnreadableFile_IsSkipped()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "Needs a POSIX user the mode bits bind.");
        string unreadable = _temp.WriteFile("locked.reads.txt", "/repo/tests/B.Tests/B.Tests.csproj\n/repo/global.json\n");
        _ = _temp.WriteFile("a.reads.txt", Project + "\n/repo/global.json\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(unreadable, UnixFileMode.None);
        }

        (string project, _) = Assert.Single(Read());

        Assert.Equal(Project, project);
    }

    [Fact]
    public void Read_OnlyReadsFilesAreRead()
    {
        _ = _temp.WriteFile("a.anaedge.txt", Project + "\n/repo/src/Rules/Rules.csproj\n");
        _ = _temp.WriteFile("a.asmref.txt", Project);
        _ = _temp.WriteFile("b.reads.txt", "/repo/tests/B.Tests/B.Tests.csproj\n/repo/global.json\n");

        (string project, _) = Assert.Single(Read());

        Assert.Equal("/repo/tests/B.Tests/B.Tests.csproj", project);
    }

    // A missing run dir is no evidence for any project (an empty map), not a failure.
    [Fact]
    public void Read_AMissingRunDirectory_GivesAnEmptyMap()
        => Assert.Empty(ReadsReader.Read(_temp.Combine("nowhere")));
}
