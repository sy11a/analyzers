using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The shared sidecar reader behind `.asmref.txt`, `.anaedge.txt` and `.reads.txt` (#1233): one loop with two strictnesses. The strictness is the
// whole difference between the sidecars, so the rows run both readings over the same run dir. Every row fails on the base commit, where
// `SidecarReader` does not exist (the three readers each held a copy of the loop).
public sealed class SidecarReaderTests : IDisposable
{
    private const string Pattern = "*.side.txt";
    private const string Project = "/repo/tests/A.Tests/A.Tests.csproj";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    // The same two evaluations of one project: the lenient reading unites them, the strict one intersects them.
    [Fact]
    public void TwoEvaluationsOfOneProject_UniteWhenLenientAndIntersectWhenStrict()
    {
        _ = _temp.WriteFile("a.side.txt", Project + "\n/repo/one\n/repo/two\n");
        _ = _temp.WriteFile("b.side.txt", Project + "\n/repo/two\n/repo/three\n");

        (_, IReadOnlySet<string> lenient) = Assert.Single(SidecarReader.ReadLenient(_temp.Path, Pattern));
        IReadOnlyDictionary<string, IReadOnlySet<string>>? strictMap = SidecarReader.ReadStrict(_temp.Path, Pattern);

        Assert.Equal(["/repo/one", "/repo/three", "/repo/two"], lenient.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.NotNull(strictMap);
        (_, IReadOnlySet<string> strict) = Assert.Single(strictMap);
        Assert.Equal(["/repo/two"], strict.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    // An empty file or a blank first line: the lenient reading skips the file, the strict one is unclear (null).
    [Theory]
    [InlineData("")]
    [InlineData("\n/repo/one\n")]
    [InlineData("   \n")]
    public void AFileWithoutAProject_IsSkippedWhenLenientAndUnclearWhenStrict(string content)
    {
        _ = _temp.WriteFile("a.side.txt", Project + "\n/repo/one\n");
        _ = _temp.WriteFile("broken.side.txt", content);

        (string project, _) = Assert.Single(SidecarReader.ReadLenient(_temp.Path, Pattern));

        Assert.Equal(Project, project);
        Assert.Null(SidecarReader.ReadStrict(_temp.Path, Pattern));
    }

    // A missing run dir is an empty map in both readings: no project has evidence.
    [Fact]
    public void AMissingRunDirectory_IsAnEmptyMapInBothReadings()
    {
        string missing = _temp.Combine("nowhere");

        Assert.Empty(SidecarReader.ReadLenient(missing, Pattern));
        IReadOnlyDictionary<string, IReadOnlySet<string>>? strict = SidecarReader.ReadStrict(missing, Pattern);
        Assert.NotNull(strict);
        Assert.Empty(strict);
    }

    // The pattern picks the files: other sidecars of the run dir are not read.
    [Fact]
    public void OnlyTheFilesOfThePatternAreRead()
    {
        _ = _temp.WriteFile("a.side.txt", Project + "\n/repo/one\n");
        _ = _temp.WriteFile("a.other.txt", "/repo/tests/B.Tests/B.Tests.csproj\n");

        (string project, _) = Assert.Single(SidecarReader.ReadLenient(_temp.Path, Pattern));

        Assert.Equal(Project, project);
    }

    // The payload loop the untested reader shares: it starts at the given line and normalises and skips blanks like the sidecars do.
    [Fact]
    public void AddPayload_StartsAtTheGivenLineAndSkipsBlanks()
    {
        HashSet<string> set = [with(StringComparer.Ordinal)];

        SidecarReader.AddPayload(set, ["project", "ownCompile=3", " /repo/a/../b ", string.Empty, "  "], firstLine: 2);

        Assert.Equal([with(global::System.StringComparer.Ordinal), "/repo/b"], set);
    }
}
