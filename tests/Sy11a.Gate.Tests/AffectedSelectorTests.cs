using Sy11a.Gate.Affected;

namespace Sy11a.Gate.Tests;

public sealed class AffectedSelectorTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-select-").FullName;
    private readonly ProjectGraph _graph;

    public AffectedSelectorTests()
    {
        foreach (string? name in new[] { "Lib", "Mid", "App", "Other", "Outside" })
        {
            Touch($"src/{name}/{name}.csproj");
        }

        Touch("src/App/fixtures/Fx/Fx.csproj");

        // App -> Mid -> Lib -> Outside (not in the solution); App -> Lib as well; Other stands alone.
        _graph = new ProjectGraph(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [Csproj("Lib")] = new List<string> { Csproj("Outside") },
            [Csproj("Mid")] = new List<string> { Csproj("Lib") },
            [Csproj("App")] = new List<string> { Csproj("Mid"), Csproj("Lib") },
            [Csproj("Other")] = new List<string>(),
        });
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void FileInLeafProject_SelectsOnlyThatProject()
    {
        AffectedSelection selection = Select("src/App/Program.cs");

        Assert.Equal(AffectedKind.Projects, selection.Kind);
        Assert.Equal([("App", SelectionReason.Changed, null)], Summary(selection));
    }

    [Fact]
    public void FileInLibrary_SelectsTransitiveDependentsWithNearestVia()
    {
        AffectedSelection selection = Select("src/Lib/Calculator.cs");

        Assert.Equal(AffectedKind.Projects, selection.Kind);
        Assert.Equal(
            [
                ("App", SelectionReason.Dependent, "Lib"),
                ("Lib", SelectionReason.Changed, null),
                ("Mid", SelectionReason.Dependent, "Lib"),
            ],
            Summary(selection));
    }

    [Fact]
    public void FileInMiddleProject_ReachesDependentsThroughIt()
    {
        AffectedSelection selection = Select("src/Mid/Thing.cs");

        Assert.Equal(
            [("App", SelectionReason.Dependent, "Mid"), ("Mid", SelectionReason.Changed, null)],
            Summary(selection));
    }

    [Fact]
    public void ProjectPaths_AreTheFullCsprojPaths()
    {
        AffectedSelection selection = Select("src/Other/x.cs");

        Assert.Equal(Csproj("Other"), Assert.Single(selection.Projects).FullPath);
    }

    [Fact]
    public void NestedFixtureProjectOutsideTheGraph_IsIgnored()
    {
        AffectedSelection selection = Select("src/App/fixtures/Fx/x.cs");

        Assert.Equal(AffectedKind.Nothing, selection.Kind);
        Assert.Empty(selection.Projects);
    }

    [Fact]
    public void FileInProjectOutsideTheSolution_SelectsItsDependentsNotItself()
    {
        AffectedSelection selection = Select("src/Outside/o.cs");

        Assert.Equal(
            [
                ("App", SelectionReason.Dependent, "Lib"),
                ("Lib", SelectionReason.Dependent, "Outside"),
                ("Mid", SelectionReason.Dependent, "Lib"),
            ],
            Summary(selection));
    }

    [Fact]
    public void DeletedFileWithGoneDirectory_MapsViaNearestExistingAncestor()
    {
        AffectedSelection selection = Select("src/Other/Gone/Deep/old.cs");

        Assert.Equal([("Other", SelectionReason.Changed, null)], Summary(selection));
    }

    [Theory]
    [InlineData("Directory.Build.props")]
    [InlineData("Directory.Build.targets")]
    [InlineData("Directory.Packages.props")]
    [InlineData("global.json")]
    [InlineData(".editorconfig")]
    [InlineData("NuGet.config")]
    [InlineData("x.globalconfig")]
    [InlineData("X.slnx")]
    [InlineData("X.sln")]
    public void BuildAffectingFileOutsideEveryProject_SwitchesToFull(string file)
    {
        AffectedSelection selection = Select("src/App/Program.cs", file);

        Assert.Equal(AffectedKind.Full, selection.Kind);
        Assert.Equal(file, selection.FullReason);
        Assert.Empty(selection.Projects);
    }

    [Fact]
    public void FullReason_IsTheFirstInOrdinalOrderWhateverTheInputOrder()
    {
        AffectedSelection selection = Select("src/App/Program.cs", "global.json", "docs/a.md", "Directory.Build.props", "X.slnx");

        Assert.Equal(AffectedKind.Full, selection.Kind);
        Assert.Equal("Directory.Build.props", selection.FullReason);
    }

    [Fact]
    public void EditorconfigInsideAProject_BelongsToThatProject()
    {
        AffectedSelection selection = Select("src/App/.editorconfig");

        Assert.Equal(AffectedKind.Projects, selection.Kind);
        Assert.Null(selection.FullReason);
        Assert.Equal([("App", SelectionReason.Changed, null)], Summary(selection));
    }

    [Fact]
    public void OnlyDocs_SelectsNothing()
    {
        AffectedSelection selection = Select("docs/a.md", "README.md", ".github/workflows/ci.yml");

        Assert.Equal(AffectedKind.Nothing, selection.Kind);
        Assert.Empty(selection.Projects);
        Assert.Null(selection.FullReason);
    }

    [Fact]
    public void NoChangedFiles_SelectsNothing() => Assert.Equal(AffectedKind.Nothing, Select().Kind);

    private AffectedSelection Select(params string[] changedFiles) =>
        AffectedSelector.Select(_root, changedFiles, _graph);

    private static (string Name, SelectionReason Reason, string? Via)[] Summary(AffectedSelection selection) =>
        [.. selection.Projects.OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => (p.Name, p.Reason, p.Via))];

    private string Csproj(string name) => Path.Combine(_root, "src", name, name + ".csproj");

    private void Touch(string relativePath)
    {
        string full = Path.Combine(_root, relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, string.Empty);
    }
}
