using System.Text.Json;
using System.Xml.Linq;
using Sy11a.Gate.Affected;
using Sy11a.Gate.FileTree;
using Sy11a.Lint.Cli;

namespace Sy11a.Lint.SmallTests;

public sealed class SelectionFileTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-selection-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Write_ForAProjectTarget_WritesSortedRelativeSlnx()
    {
        string slnfDir = Directory.CreateDirectory(Path.Combine(_root, "tmp", "slnf")).FullName;
        string target = Path.Combine(_root, "repo", "App", "App.csproj");

        (string path, TreeWriteRefusal? refusal) = SelectionFile.Write(slnfDir, target, target, [Project("repo/Lib/Lib.csproj"), Project("repo/App/App.csproj")], _root);

        Assert.Null(refusal);
        Assert.Equal(Path.Combine(slnfDir, "selection.slnx"), path);
        XElement[] projects = [.. XDocument.Load(path).Root!.Elements("Project")];
        Assert.Equal(["../../repo/App/App.csproj", "../../repo/Lib/Lib.csproj"], projects.Select(p => (string?)p.Attribute("Path")), StringComparer.Ordinal);
    }

    [Fact]
    public void Write_ForAProjectPathWithAmpersand_EscapesItAndParsesAsXml()
    {
        string slnfDir = Directory.CreateDirectory(Path.Combine(_root, "slnf")).FullName;
        string target = Path.Combine(_root, "A&B", "App.csproj");

        (string path, TreeWriteRefusal? refusal) = SelectionFile.Write(slnfDir, target, target, [Project("A&B/App.csproj")], _root);

        Assert.Null(refusal);
        string text = File.ReadAllText(path);
        Assert.Contains("A&amp;B/App.csproj", text, StringComparison.Ordinal);
        XElement project = Assert.Single(XDocument.Parse(text).Root!.Elements("Project"));
        Assert.Equal("../A&B/App.csproj", (string?)project.Attribute("Path"));
    }

    [Fact]
    public void Write_ForASolutionTarget_WritesSlnfOfThatSolution()
    {
        string slnfDir = Directory.CreateDirectory(Path.Combine(_root, "slnf")).FullName;
        string solution = Path.Combine(_root, "repo", "All.slnx");

        (string path, TreeWriteRefusal? refusal) = SelectionFile.Write(slnfDir, solution, solution, [Project("repo/Lib/Lib.csproj"), Project("repo/App/App.csproj")], _root);

        Assert.Null(refusal);
        Assert.Equal(Path.Combine(slnfDir, "selection.slnf"), path);
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement entry = doc.RootElement.GetProperty("solution");
        Assert.Equal(solution, entry.GetProperty("path").GetString());
        Assert.Equal(["App/App.csproj", "Lib/Lib.csproj"], entry.GetProperty("projects").EnumerateArray().Select(e => e.GetString()), StringComparer.Ordinal);
    }

    [Fact]
    public void Write_ForASlnfTargetWithBackslashPath_ResolvesTheParentSolution()
    {
        string slnfDir = Directory.CreateDirectory(Path.Combine(_root, "slnf")).FullName;
        string filterDir = Directory.CreateDirectory(Path.Combine(_root, "repo", "filters")).FullName;
        string filter = Path.Combine(filterDir, "Some.slnf");
        File.WriteAllText(filter, """{ "solution": { "path": "..\\All.slnx", "projects": [ "App\\App.csproj" ] } }""");

        (string path, TreeWriteRefusal? refusal) = SelectionFile.Write(slnfDir, filter, SelectionFile.ParentSolutionOf(filter), [Project("repo/App/App.csproj")], _root);

        Assert.Null(refusal);
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement entry = doc.RootElement.GetProperty("solution");
        Assert.Equal(Path.Combine(_root, "repo", "All.slnx"), entry.GetProperty("path").GetString());
        Assert.Equal(["App/App.csproj"], entry.GetProperty("projects").EnumerateArray().Select(e => e.GetString()), StringComparer.Ordinal);
    }

    // #601: the parent is resolved once, at the base check; Write names that
    // parent and never opens the filter again, so a filter that changed or
    // vanished after the check cannot move the selection or throw.
    [Fact]
    public void Write_ForASlnfTarget_NamesTheResolvedParentAndDoesNotReadTheFilterAgain()
    {
        string slnfDir = Directory.CreateDirectory(Path.Combine(_root, "slnf")).FullName;
        string filterDir = Directory.CreateDirectory(Path.Combine(_root, "repo", "filters")).FullName;
        string filter = Path.Combine(filterDir, "Some.slnf");
        File.WriteAllText(filter, """{ "solution": { "path": "..\\All.slnx", "projects": [] } }""");
        string parent = SelectionFile.ParentSolutionOf(filter);
        File.WriteAllText(filter, "{ not json");

        (string path, TreeWriteRefusal? refusal) = SelectionFile.Write(slnfDir, filter, parent, [Project("repo/App/App.csproj")], _root);

        Assert.Null(refusal);
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(Path.Combine(_root, "repo", "All.slnx"), doc.RootElement.GetProperty("solution").GetProperty("path").GetString());
    }

    [Theory]
    [InlineData("{ not json", "is not a readable solution filter")]
    [InlineData("""{ "solution": { "projects": [] } }""", "the .slnf is missing solution.path")]
    [InlineData("""{ "solution": { "path": "" } }""", "the .slnf is missing solution.path")]
    [InlineData("""{ "other": 1 }""", "the .slnf is missing solution.path")]
    public void ParentSolutionOf_ForAMalformedSlnf_ThrowsAffectedException(string content, string expectedMessage)
    {
        string filter = Path.Combine(_root, "Bad.slnf");
        File.WriteAllText(filter, content);

        AffectedException ex = Assert.Throws<AffectedException>(() => SelectionFile.ParentSolutionOf(filter));

        Assert.Contains(filter, ex.Message, StringComparison.Ordinal);
        Assert.Contains(expectedMessage, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("All.sln")]
    [InlineData("All.slnx")]
    [InlineData("App/App.csproj")]
    [InlineData("App/App.fsproj")]
    [InlineData("Dir/Pack.proj")]
    public void ResolveBaseDirectory_ForASolutionOrProjectTarget_IsTheTargetsOwnDirectory(string relativeTarget)
    {
        string target = Path.Combine(_root, "repo", relativeTarget);

        string baseDirectory = SelectionFile.ResolveBaseDirectory(target);

        Assert.Equal(Path.GetDirectoryName(target), baseDirectory);
    }

    [Fact]
    public void ResolveBaseDirectory_ForASlnfTarget_IsTheParentSolutionsDirectory_NotTheFiltersOwn()
    {
        string filterDir = Directory.CreateDirectory(Path.Combine(_root, "repo", "filters")).FullName;
        string filter = Path.Combine(filterDir, "Some.slnf");
        File.WriteAllText(filter, """{ "solution": { "path": "../All.slnx", "projects": [ "App\\App.csproj" ] } }""");

        string baseDirectory = SelectionFile.ResolveBaseDirectory(filter);

        Assert.Equal(Path.Combine(_root, "repo"), baseDirectory);
    }

    [Fact]
    public void ResolveBaseDirectory_ForASlnfWithABackslashSolutionPath_IsTheParentSolutionsDirectory()
    {
        string filterDir = Directory.CreateDirectory(Path.Combine(_root, "repo", "filters")).FullName;
        string filter = Path.Combine(filterDir, "Some.slnf");
        File.WriteAllText(filter, """{ "solution": { "path": "..\\sub\\All.slnx", "projects": [] } }""");

        string baseDirectory = SelectionFile.ResolveBaseDirectory(filter);

        Assert.Equal(Path.Combine(_root, "repo", "sub"), baseDirectory);
    }

    [Fact]
    public void ResolveBaseDirectory_ForASlnfTargetIsCaseInsensitiveOnTheExtension()
    {
        string filter = Path.Combine(_root, "repo", "Some.SLNF");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(filter)!);
        File.WriteAllText(filter, """{ "solution": { "path": "other/All.sln", "projects": [] } }""");

        Assert.Equal(Path.Combine(_root, "repo", "other"), SelectionFile.ResolveBaseDirectory(filter));
    }

    [Fact]
    public void ResolveBaseDirectory_ForAMalformedSlnf_ThrowsAffectedException()
    {
        string filter = Path.Combine(_root, "Bad.slnf");
        File.WriteAllText(filter, "{ not json");

        _ = Assert.Throws<AffectedException>(() => SelectionFile.ResolveBaseDirectory(filter));
    }

    // ---- LayoutTargetOf ----

    [Theory]
    [InlineData("repo/filters/Lib.slnf", "{ \"solution\": { \"path\": \"..\\\\All.slnx\", \"projects\": [ \"Lib\\\\Lib.csproj\" ] } }", "repo/All.slnx")]
    [InlineData("Lib.SLNF", "{ \"solution\": { \"path\": \"All.sln\", \"projects\": [] } }", "All.sln")]
    public void LayoutTargetOf_ForASlnf_IsTheParentSolutionPath(string filterRelative, string content, string expectedRelative)
    {
        string filter = Path.Combine(_root, filterRelative);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(filter)!);
        File.WriteAllText(filter, content);

        Assert.Equal(Path.Combine(_root, expectedRelative), SelectionFile.LayoutTargetOf(filter));
    }

    [Fact]
    public void LayoutTargetOf_ForASlnfWithAnAbsoluteParent_IsThatPath()
    {
        string filter = Path.Combine(_root, "Lib.slnf");
        File.WriteAllText(filter, """{ "solution": { "path": "/elsewhere/All.slnx", "projects": [] } }""");

        Assert.Equal("/elsewhere/All.slnx", SelectionFile.LayoutTargetOf(filter));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "solution": { "projects": [] } }""")]
    [InlineData("""{ "solution": { "path": "" } }""")]
    [InlineData("""{ "other": 1 }""")]
    public void LayoutTargetOf_ForASlnfWithoutAReadableParent_IsTheSlnfItself(string content)
    {
        string filter = Path.Combine(_root, "Bad.slnf");
        File.WriteAllText(filter, content);

        Assert.Equal(filter, SelectionFile.LayoutTargetOf(filter));
    }

    [Fact]
    public void LayoutTargetOf_ForAMissingSlnf_IsTheSlnfItself()
    {
        string filter = Path.Combine(_root, "Missing.slnf");

        Assert.Equal(filter, SelectionFile.LayoutTargetOf(filter));
    }

    [Theory]
    [InlineData("/repo/All.sln")]
    [InlineData("/repo/All.slnx")]
    [InlineData("/repo/src/App/App.csproj")]
    [InlineData("/repo/src/App/App.fsproj")]
    [InlineData("/repo")]
    public void LayoutTargetOf_ForAnyOtherTarget_IsUnchanged(string target)
        => Assert.Equal(target, SelectionFile.LayoutTargetOf(target));

    private SelectedProject Project(string relativePath)
    {
        string full = Path.Combine(_root, relativePath);
        return new SelectedProject(Path.GetFileNameWithoutExtension(full), full, SelectionReason.Changed, Via: null);
    }
}
