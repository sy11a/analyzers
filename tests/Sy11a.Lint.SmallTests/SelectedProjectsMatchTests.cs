using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The selected-projects match of <c>check --affected</c>: which projects are the direct references of the selection, and the
/// layout set (the manifest plus the compiled references) SY-LAYOUT judges.
/// </summary>
public sealed class SelectedProjectsMatchTests
{
    private const string App = "/repo/src/App/App.csproj";
    private const string Lib = "/repo/src/Lib/Lib.csproj";
    private const string Support = "/repo/tests/Support/Support.csproj";

    private static SelectedProject Selected(string path) =>
        new(Path.GetFileNameWithoutExtension(path), path, SelectionReason.Changed, Via: null);

    private static CompiledProject Compiled(string path) =>
        new(Path.GetFileNameWithoutExtension(path), "net10.0", "/sarif/" + Path.GetFileNameWithoutExtension(path) + ".sarif", path);

    private static Dictionary<string, IReadOnlyList<string>> Dependents(params (string Referenced, string[] By)[] edges) =>
        edges.ToDictionary(e => e.Referenced, e => (IReadOnlyList<string>)e.By, StringComparer.Ordinal);

    // ---- DirectReferencesOf ----

    [Fact]
    public void DirectReferencesOf_NullMap_IsEmpty()
        => Assert.Empty(SelectedProjectsMatch.DirectReferencesOf([Selected(App)], dependents: null));

    [Fact]
    public void DirectReferencesOf_EmptyMap_IsEmpty()
        => Assert.Empty(SelectedProjectsMatch.DirectReferencesOf([Selected(App)], Dependents()));

    [Fact]
    public void DirectReferencesOf_NothingSelected_IsEmpty()
        => Assert.Empty(SelectedProjectsMatch.DirectReferencesOf([], Dependents((Lib, [App]))));

    [Fact]
    public void DirectReferencesOf_IsEveryProjectASelectedProjectReferences()
    {
        Dictionary<string, IReadOnlyList<string>> dependents = Dependents(
            (Lib, [App, "/repo/src/Other/Other.csproj"]),
            (Support, [App]),
            ("/repo/src/Unrelated/Unrelated.csproj", ["/repo/src/Other/Other.csproj"]));

        List<string> references = SelectedProjectsMatch.DirectReferencesOf([Selected(App)], dependents);

        Assert.Equal([Lib, Support], references);
    }

    [Fact]
    public void DirectReferencesOf_ExcludesTheSelectedProjectsThemselves()
    {
        // App references Lib and both are selected: Lib is in the manifest already, so it is no extra reference.
        Dictionary<string, IReadOnlyList<string>> dependents = Dependents((Lib, [App]), (Support, [App]));

        List<string> references = SelectedProjectsMatch.DirectReferencesOf([Selected(App), Selected(Lib)], dependents);

        Assert.Equal([Support], references);
    }

    [Fact]
    public void DirectReferencesOf_IsSortedOrdinallyAndListedOnce()
    {
        Dictionary<string, IReadOnlyList<string>> dependents = Dependents(
            ("/repo/src/b/B.csproj", [App, "/repo/src/Tool/Tool.csproj"]),
            ("/repo/src/Z/Z.csproj", ["/repo/src/Tool/Tool.csproj", App]),
            ("/repo/src/a/A.csproj", [App]));

        List<string> references = SelectedProjectsMatch.DirectReferencesOf(
            [Selected(App), Selected("/repo/src/Tool/Tool.csproj")], dependents);

        Assert.Equal(["/repo/src/Z/Z.csproj", "/repo/src/a/A.csproj", "/repo/src/b/B.csproj"], references);
    }

    [Fact]
    public void DirectReferencesOf_NormalizesBothSidesOfTheComparison()
    {
        Dictionary<string, IReadOnlyList<string>> dependents = Dependents(
            ("/repo/src/App/../Lib/Lib.csproj", ["/repo/src/Other/../App/App.csproj"]));

        List<string> references = SelectedProjectsMatch.DirectReferencesOf([Selected("/repo/src//App/App.csproj")], dependents);

        Assert.Equal([Lib], references);
    }

    // ---- LayoutSet ----

    [Fact]
    public void LayoutSet_NoReferences_IsTheManifestAndNoProblem()
    {
        CompiledProject app = Compiled(App);

        (List<CompiledProject> layoutProjects, List<ToolProblem> problems) = SelectedProjectsMatch.LayoutSet([app], [], [app, Compiled(Lib)]);

        Assert.Same(app, Assert.Single(layoutProjects));
        Assert.Empty(problems);
    }

    [Fact]
    public void LayoutSet_AddsTheCompiledProjectsOfTheReferencesAfterTheManifest()
    {
        CompiledProject app = Compiled(App);
        CompiledProject lib = Compiled(Lib);
        CompiledProject support = Compiled(Support);
        CompiledProject unrelated = Compiled("/repo/src/Unrelated/Unrelated.csproj");

        (List<CompiledProject> layoutProjects, List<ToolProblem> problems) =
            SelectedProjectsMatch.LayoutSet([app], [Lib, Support], [unrelated, support, app, lib]);

        Assert.Equal([app, lib, support], layoutProjects);
        Assert.Empty(problems);
    }

    [Fact]
    public void LayoutSet_DoesNotChangeTheManifest()
    {
        CompiledProject app = Compiled(App);
        List<CompiledProject> manifest = [app];

        _ = SelectedProjectsMatch.LayoutSet(manifest, [Lib], [app, Compiled(Lib)]);

        Assert.Same(app, Assert.Single(manifest));
    }

    [Fact]
    public void LayoutSet_ReferenceWithoutACompiledRecord_IsANotBuiltProblem()
    {
        CompiledProject app = Compiled(App);

        (List<CompiledProject> layoutProjects, List<ToolProblem> problems) = SelectedProjectsMatch.LayoutSet([app], [Lib], [app]);

        Assert.Same(app, Assert.Single(layoutProjects));
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SY-NOTBUILT", problem.Id);
        Assert.Equal("Lib is a direct reference of a selected project but did not compile", problem.Message);
    }

    [Fact]
    public void LayoutSet_ProjectFileExtensionIsMatchedCaseInsensitively()
    {
        (_, List<ToolProblem> problems) = SelectedProjectsMatch.LayoutSet([], ["/repo/src/Lib/Lib.CSPROJ"], []);

        Assert.Equal("SY-NOTBUILT", Assert.Single(problems).Id);
    }

    [Fact]
    public void LayoutSet_MissingReferenceThatIsNoCsproj_IsSkippedSilently()
    {
        (List<CompiledProject> layoutProjects, List<ToolProblem> problems) =
            SelectedProjectsMatch.LayoutSet([], ["/repo/src/Native/Native.vcxproj", "/repo/src/Fs/Fs.fsproj"], []);

        Assert.Empty(layoutProjects);
        Assert.Empty(problems);
    }

    [Fact]
    public void LayoutSet_CompiledRecordWithoutAProjectPath_IsNoMatch()
    {
        CompiledProject pathless = new("Lib", "net10.0", "/sarif/Lib.sarif");

        (List<CompiledProject> layoutProjects, List<ToolProblem> problems) = SelectedProjectsMatch.LayoutSet([], [Lib], [pathless]);

        Assert.Empty(layoutProjects);
        Assert.Equal("SY-NOTBUILT", Assert.Single(problems).Id);
    }

    [Fact]
    public void LayoutSet_MatchesTheNormalizedProjectPath()
    {
        CompiledProject lib = Compiled("/repo/src/App/../Lib/Lib.csproj");

        (List<CompiledProject> layoutProjects, List<ToolProblem> problems) = SelectedProjectsMatch.LayoutSet([], [Lib], [lib]);

        Assert.Same(lib, Assert.Single(layoutProjects));
        Assert.Empty(problems);
    }

    [Fact]
    public void LayoutSet_ReportsEveryMissingReference()
    {
        (_, List<ToolProblem> problems) = SelectedProjectsMatch.LayoutSet([], [Lib, Support], []);

        Assert.Equal(
            ["Lib is a direct reference of a selected project but did not compile", "Support is a direct reference of a selected project but did not compile"],
            problems.Select(p => p.Message),
            StringComparer.Ordinal);
    }
}
