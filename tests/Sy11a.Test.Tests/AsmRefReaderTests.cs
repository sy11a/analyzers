using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class AsmRefReaderTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Read_MapsTheFirstLineToTheReferencesOnTheOtherLines()
    {
        _ = _temp.WriteFile("a.asmref.txt", "/repo/src/A.Tests/A.Tests.csproj\n/repo/src/A/A.csproj\n/repo/src/B/B.csproj\n");

        (string project, IReadOnlySet<string> references) = Assert.Single(AsmRefReader.Read(_temp.Path));

        Assert.Equal("/repo/src/A.Tests/A.Tests.csproj", project);
        Assert.Equal(["/repo/src/A/A.csproj", "/repo/src/B/B.csproj"], references.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    // A multi-targeted project writes one file per target framework evaluation.
    [Fact]
    public void Read_TwoEvaluationFilesOfOneProject_GiveTheUnionOfTheirReferences()
    {
        _ = _temp.WriteFile("a.asmref.txt", "/repo/src/A.Tests/A.Tests.csproj\n/repo/src/A/A.csproj\n/repo/src/B/B.csproj");
        _ = _temp.WriteFile("b.asmref.txt", "/repo/src/A.Tests/A.Tests.csproj\n/repo/src/B/B.csproj\n/repo/src/C/C.csproj");

        (string project, IReadOnlySet<string> references) = Assert.Single(AsmRefReader.Read(_temp.Path));

        Assert.Equal("/repo/src/A.Tests/A.Tests.csproj", project);
        Assert.Equal(
            ["/repo/src/A/A.csproj", "/repo/src/B/B.csproj", "/repo/src/C/C.csproj"],
            references.Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    [Fact]
    public void Read_OneFilePerProject_GivesOneEntryPerProject()
    {
        _ = _temp.WriteFile("a.asmref.txt", "/repo/src/A.Tests/A.Tests.csproj\n/repo/src/A/A.csproj");
        _ = _temp.WriteFile("b.asmref.txt", "/repo/src/A/A.csproj");

        IReadOnlyDictionary<string, IReadOnlySet<string>> map = AsmRefReader.Read(_temp.Path);

        Assert.Equal(["/repo/src/A.Tests/A.Tests.csproj", "/repo/src/A/A.csproj"], map.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal(["/repo/src/A/A.csproj"], map["/repo/src/A.Tests/A.Tests.csproj"].Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Empty(map["/repo/src/A/A.csproj"]);
    }

    [Fact]
    public void Read_NormalisesDotDotSegmentsAndSurroundingWhitespace()
    {
        _ = _temp.WriteFile("a.asmref.txt", "  /repo/src/A.Tests/A.Tests.csproj \n/repo/src/Other/../A/A.csproj\n\t/repo/src/B/B.csproj");

        (string project, IReadOnlySet<string> references) = Assert.Single(AsmRefReader.Read(_temp.Path));

        Assert.Equal("/repo/src/A.Tests/A.Tests.csproj", project);
        Assert.Equal(["/repo/src/A/A.csproj", "/repo/src/B/B.csproj"], references.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void Read_BackslashesOnWindows_AreFoldedIntoForwardSlashes()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "a backslash is an ordinary file-name character off Windows");
        _ = _temp.WriteFile("a.asmref.txt", "  /repo/src\\A.Tests\\A.Tests.csproj \n/repo/src/Other/../A/A.csproj\n\t/repo\\src\\B\\B.csproj");

        (string project, IReadOnlySet<string> references) = Assert.Single(AsmRefReader.Read(_temp.Path));

        Assert.Equal("/repo/src/A.Tests/A.Tests.csproj", project);
        Assert.Equal(["/repo/src/A/A.csproj", "/repo/src/B/B.csproj"], references.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void Read_BackslashesOffWindows_AreKeptVerbatim()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a path separator on Windows");
        _ = _temp.WriteFile("a.asmref.txt", "  /repo/src\\A.Tests\\A.Tests.csproj \n/repo/src/Other/../A/A.csproj\n\t/repo\\src\\B\\B.csproj");

        (string project, IReadOnlySet<string> references) = Assert.Single(AsmRefReader.Read(_temp.Path));

        Assert.Equal("/repo/src\\A.Tests\\A.Tests.csproj", project);
        Assert.Equal(["/repo/src/A/A.csproj", "/repo\\src\\B\\B.csproj"], references.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void Read_RelativePath_IsMadeFullTheWayProjectGraphDoes()
    {
        _ = _temp.WriteFile("a.asmref.txt", "src/A.Tests/A.Tests.csproj\nsrc\\A\\A.csproj");
        ProjectGraph graph = new(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["src/A.Tests/A.Tests.csproj"] = ["src\\A\\A.csproj"],
        });

        (string project, IReadOnlySet<string> references) = Assert.Single(AsmRefReader.Read(_temp.Path));

        Assert.Equal(Assert.Single(graph.Projects), project);
        Assert.Equal(graph.DirectReferences("src/A.Tests/A.Tests.csproj"), references.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.True(Path.IsPathFullyQualified(project));
    }

    [Fact]
    public void Read_MissingRunDirectory_GivesAnEmptyMap()
        => Assert.Empty(AsmRefReader.Read(_temp.Combine("missing")));

    [Fact]
    public void Read_EmptyFile_IsIgnored()
    {
        _ = _temp.WriteFile("a.asmref.txt", string.Empty);

        Assert.Empty(AsmRefReader.Read(_temp.Path));
    }

    [Fact]
    public void Read_BlankFirstLine_IsIgnored()
    {
        _ = _temp.WriteFile("a.asmref.txt", "  \n/repo/src/A/A.csproj");

        Assert.Empty(AsmRefReader.Read(_temp.Path));
    }

    [Fact]
    public void Read_BlankReferenceLines_AreIgnored()
    {
        _ = _temp.WriteFile("a.asmref.txt", "/repo/src/A.Tests/A.Tests.csproj\n\n   \n/repo/src/A/A.csproj\n\n");

        (_, IReadOnlySet<string> references) = Assert.Single(AsmRefReader.Read(_temp.Path));

        Assert.Equal(["/repo/src/A/A.csproj"], references.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void Read_OnlyAsmRefFiles_AreRead()
    {
        _ = _temp.WriteFile("a.ref.txt", "/repo/src/A.Tests/A.Tests.csproj\n/repo/src/Analyzer/Analyzer.csproj");
        _ = _temp.WriteFile("a.test.txt", "project=/repo/src/A.Tests/A.Tests.csproj");
        _ = _temp.WriteFile("b.asmref.txt", "/repo/src/B.Tests/B.Tests.csproj");

        (string project, _) = Assert.Single(AsmRefReader.Read(_temp.Path));

        Assert.Equal("/repo/src/B.Tests/B.Tests.csproj", project);
    }
}
