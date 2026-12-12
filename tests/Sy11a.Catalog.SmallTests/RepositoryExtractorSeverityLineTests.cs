using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.SmallTests;

public sealed class RepositoryExtractorSeverityLineTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void StripRepoSeverityLines_RemovesOnlySeverityLinesOfBothKinds()
    {
        string path = _temp.WriteFile(".editorconfig", string.Join('\n',
            "root = true",
            "[*.cs]",
            "dotnet_diagnostic.CA1001.severity = none",
            "  dotnet_diagnostic.CA1002.severity=warning  ",
            "dotnet_analyzer_diagnostic.severity = error",
            "dotnet_analyzer_diagnostic.category-Style.severity = suggestion",
            "dotnet_diagnostic.CA1003.severity = none # comment",
            "dotnet_style_qualification = true",
            "# dotnet_diagnostic.CA1004.severity = none") + "\n");

        int removed = RepositoryExtractor.StripRepoSeverityLines(_temp.Path);

        Assert.Equal(4, removed);
        Assert.Equal(
            [
                "root = true",
                "[*.cs]",
                "dotnet_diagnostic.CA1003.severity = none # comment",
                "dotnet_style_qualification = true",
                "# dotnet_diagnostic.CA1004.severity = none",
            ],
            File.ReadAllLines(path));
    }

    [Fact]
    public void StripRepoSeverityLines_GlobalconfigFilesAreStrippedToo()
    {
        string path = _temp.WriteFile("sub/a.globalconfig", "is_global = true\r\ndotnet_diagnostic.CA1001.severity = error\r\n");

        int removed = RepositoryExtractor.StripRepoSeverityLines(_temp.Path);

        Assert.Equal(1, removed);
        Assert.Equal(["is_global = true"], File.ReadAllLines(path));
    }

    [Fact]
    public void StripRepoSeverityLines_VeryLongNearMatchLine_CompletesWithoutThrowing()
    {
        string line = "dotnet_diagnostic.CA1001.severity = none " + new string('x', 100_000) + " y";
        string path = _temp.WriteFile(".editorconfig", line + "\n");

        int removed = RepositoryExtractor.StripRepoSeverityLines(_temp.Path);

        Assert.Equal(0, removed);
        Assert.Equal([line], File.ReadAllLines(path));
    }
}
