using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The reader of the `.anaedge.txt` files (#1196): the shape of `AsmRefReader`, stricter where a lenient read would
// narrow the selection too much (evaluations intersect; an unclear file makes the whole read unclear).
public sealed class AnalyzerEdgeReaderTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private IReadOnlyDictionary<string, IReadOnlySet<string>> ReadClear()
    {
        IReadOnlyDictionary<string, IReadOnlySet<string>>? map = AnalyzerEdgeReader.Read(_temp.Path);
        Assert.NotNull(map);
        return map;
    }

    [Fact]
    public void Read_MapsTheFirstLineToTheAnalyzerEdgesOnTheOtherLines()
    {
        _ = _temp.WriteFile("a.anaedge.txt", "/repo/tests/A.Tests/A.Tests.csproj\n/repo/src/Rules/Rules.csproj\n/repo/src/Suppressors/Suppressors.csproj\n");

        (string project, IReadOnlySet<string> edges) = Assert.Single(ReadClear());

        Assert.Equal("/repo/tests/A.Tests/A.Tests.csproj", project);
        Assert.Equal(["/repo/src/Rules/Rules.csproj", "/repo/src/Suppressors/Suppressors.csproj"], edges.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    // A project with no analyzer edge still has its evidence: an entry with an empty set.
    [Fact]
    public void Read_AProjectWithoutAnalyzerEdges_HasAnEmptyEntry()
    {
        _ = _temp.WriteFile("a.anaedge.txt", "/repo/src/A/A.csproj\n");

        (string project, IReadOnlySet<string> edges) = Assert.Single(ReadClear());

        Assert.Equal("/repo/src/A/A.csproj", project);
        Assert.Empty(edges);
    }

    // A multi-targeted project writes one file per target framework: an edge is an analyzer edge only if every
    // evaluation says so.
    [Fact]
    public void Read_TwoEvaluationFilesOfOneProject_GiveTheIntersectionOfTheirEdges()
    {
        _ = _temp.WriteFile("a.anaedge.txt", "/repo/tests/A.Tests/A.Tests.csproj\n/repo/src/Rules/Rules.csproj\n/repo/src/Suppressors/Suppressors.csproj");
        _ = _temp.WriteFile("b.anaedge.txt", "/repo/tests/A.Tests/A.Tests.csproj\n/repo/src/Rules/Rules.csproj");

        (_, IReadOnlySet<string> edges) = Assert.Single(ReadClear());

        Assert.Equal(["/repo/src/Rules/Rules.csproj"], edges.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void Read_NormalisesDotDotSegmentsSurroundingWhitespaceAndBlankLines()
    {
        _ = _temp.WriteFile("a.anaedge.txt", "  /repo/tests/A.Tests/A.Tests.csproj \n\n/repo/src/Other/../Rules/Rules.csproj\n   \n");

        (string project, IReadOnlySet<string> edges) = Assert.Single(ReadClear());

        Assert.Equal("/repo/tests/A.Tests/A.Tests.csproj", project);
        Assert.Equal(["/repo/src/Rules/Rules.csproj"], edges.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void Read_OnlyAnalyzerEdgeFiles_AreRead()
    {
        _ = _temp.WriteFile("a.ref.txt", "/repo/tests/A.Tests/A.Tests.csproj\n/repo/src/Rules/Rules.csproj");
        _ = _temp.WriteFile("a.asmref.txt", "/repo/tests/A.Tests/A.Tests.csproj");
        _ = _temp.WriteFile("b.anaedge.txt", "/repo/tests/B.Tests/B.Tests.csproj");

        (string project, _) = Assert.Single(ReadClear());

        Assert.Equal("/repo/tests/B.Tests/B.Tests.csproj", project);
    }

    // A missing run dir is no evidence for any project (an empty map), not a failure.
    [Fact]
    public void Read_MissingRunDirectory_GivesAnEmptyMap()
    {
        IReadOnlyDictionary<string, IReadOnlySet<string>>? map = AnalyzerEdgeReader.Read(_temp.Combine("missing"));

        Assert.NotNull(map);
        Assert.Empty(map);
    }

    // MSBuild always writes line 1: an empty file is a broken write, and the whole read is unclear.
    [Fact]
    public void Read_AnEmptyFile_MakesTheReadUnclear()
    {
        _ = _temp.WriteFile("a.anaedge.txt", "/repo/tests/A.Tests/A.Tests.csproj\n/repo/src/Rules/Rules.csproj");
        _ = _temp.WriteFile("b.anaedge.txt", string.Empty);

        Assert.Null(AnalyzerEdgeReader.Read(_temp.Path));
    }

    [Fact]
    public void Read_ABlankFirstLine_MakesTheReadUnclear()
    {
        _ = _temp.WriteFile("a.anaedge.txt", "  \n/repo/src/Rules/Rules.csproj");

        Assert.Null(AnalyzerEdgeReader.Read(_temp.Path));
    }
}
