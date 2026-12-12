namespace Sy11a.Test.Tests;

public sealed class FileCoverageTests
{
    private static FileCoverage Of(params (string Path, (int Line, int Hits)[] Lines)[] files)
    {
        Dictionary<string, Dictionary<int, int>> map = [with(StringComparer.Ordinal)];
        foreach ((string path, (int Line, int Hits)[] lines) in files)
        {
            map[path] = lines.ToDictionary(static l => l.Line, static l => l.Hits);
        }

        return new FileCoverage(map);
    }

    [Fact]
    public void Merge_TakesTheUnionOfFilesAndTheMaximumPerLine()
    {
        FileCoverage first = Of(("a.cs", [(1, 0), (2, 5)]), ("b.cs", [(1, 1)]));
        FileCoverage second = Of(("a.cs", [(1, 3), (2, 1), (3, 0)]), ("c.cs", [(7, 2)]));

        FileCoverage merged = FileCoverage.Merge([first, second]);

        Assert.Equal(["a.cs", "b.cs", "c.cs"], merged.Files.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal(3, merged.Files["a.cs"][1]);
        Assert.Equal(5, merged.Files["a.cs"][2]);
        Assert.Equal(0, merged.Files["a.cs"][3]);
        Assert.Equal(1, merged.Files["b.cs"][1]);
        Assert.Equal(2, merged.Files["c.cs"][7]);
    }

    [Fact]
    public void Merge_OfNothing_IsEmpty()
        => Assert.Empty(FileCoverage.Merge([]).Files);

    [Fact]
    public void Constructor_CopiesTheDictionaries()
    {
        Dictionary<int, int> inner = new() { [1] = 1 };
        Dictionary<string, Dictionary<int, int>> outer = new(StringComparer.Ordinal) { ["a.cs"] = inner };

        FileCoverage coverage = new(outer);
        inner[1] = 99;
        inner[2] = 1;
        outer["b.cs"] = [];
        _ = outer.Remove("a.cs");

        KeyValuePair<string, IReadOnlyDictionary<int, int>> file = Assert.Single(coverage.Files);
        Assert.Equal("a.cs", file.Key);
        KeyValuePair<int, int> line = Assert.Single(file.Value);
        Assert.Equal(1, line.Key);
        Assert.Equal(1, line.Value);
    }
}
