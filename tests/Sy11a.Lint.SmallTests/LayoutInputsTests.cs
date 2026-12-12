using Sy11a.Gate.Affected;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The SY-LAYOUT inputs: the root the tests/-versus-production split is measured from, and the direct dependents of every
/// referenced project, both read from the graph the check already loaded.
/// </summary>
public sealed class LayoutInputsTests
{
    private const string Repo = "/repo";

    // ---- RootOf ----

    [Theory]
    [InlineData("/repo/Product.sln")]
    [InlineData("/repo/Product.slnx")]
    [InlineData("/repo/Product.slnf")]
    [InlineData("/repo/Product.SLN")]
    [InlineData("/repo/Product.SlnX")]
    [InlineData("/repo/Product.SLNF")]
    public void SolutionTarget_IsMeasuredFromTheSolutionsDirectory(string target)
        => Assert.Equal("/repo", LayoutInputs.RootOf(target, Repo));

    [Fact]
    public void SolutionBelowTheRepositoryRoot_IsMeasuredFromItsOwnDirectory()
        => Assert.Equal("/repo/services/billing", LayoutInputs.RootOf("/repo/services/billing/Billing.slnx", Repo));

    [Theory]
    [InlineData("/repo/src/App/App.csproj")]
    [InlineData("/repo/App.csproj")]
    [InlineData("/repo/src/App/App.CSPROJ")]
    [InlineData("/repo/Product.slnx.bak")]
    [InlineData("/repo/Product.sln.csproj")]
    public void NonSolutionTarget_IsMeasuredFromTheRepositoryRoot(string target)
        => Assert.Equal("/repo", LayoutInputs.RootOf(target, Repo));

    [Fact]
    public void SolutionWithoutADirectory_FallsBackToTheRepositoryRoot()
        => Assert.Equal("/repo", LayoutInputs.RootOf("Product.slnx", Repo));

    [Fact]
    public void RootIsNormalized()
    {
        Assert.Equal("/repo", LayoutInputs.RootOf("/repo/sub/../Product.slnx", "/elsewhere"));
        Assert.Equal("/repo", LayoutInputs.RootOf("/repo/src/App/App.csproj", "/repo/sub/.."));
    }

    // ---- DependentsOf ----

    private static ProjectGraph Graph(params (string Project, string[] References)[] edges) =>
        new(edges.ToDictionary(e => e.Project, e => (IReadOnlyList<string>)e.References, StringComparer.Ordinal));

    [Fact]
    public void DependentsOf_MapsEachReferencedProjectToItsDirectDependents()
    {
        ProjectGraph graph = Graph(
            ("/repo/src/Lib/Lib.csproj", []),
            ("/repo/src/App/App.csproj", ["/repo/src/Lib/Lib.csproj"]),
            ("/repo/tests/Support/Support.csproj", ["/repo/src/Lib/Lib.csproj"]),
            ("/repo/tests/App.Tests/App.Tests.csproj", ["/repo/src/App/App.csproj", "/repo/tests/Support/Support.csproj"]));

        IReadOnlyDictionary<string, IReadOnlyList<string>> dependents = LayoutInputs.DependentsOf(graph);

        Assert.Equal(
            ["/repo/src/App/App.csproj", "/repo/src/Lib/Lib.csproj", "/repo/tests/Support/Support.csproj"],
            dependents.Keys.Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
        Assert.Equal(["/repo/src/App/App.csproj", "/repo/tests/Support/Support.csproj"], dependents["/repo/src/Lib/Lib.csproj"]);
        Assert.Equal(["/repo/tests/App.Tests/App.Tests.csproj"], dependents["/repo/src/App/App.csproj"]);
        Assert.Equal(["/repo/tests/App.Tests/App.Tests.csproj"], dependents["/repo/tests/Support/Support.csproj"]);
    }

    [Fact]
    public void DependentsOf_LeavesOutProjectsNothingReferences()
    {
        ProjectGraph graph = Graph(
            ("/repo/src/Lib/Lib.csproj", []),
            ("/repo/src/App/App.csproj", ["/repo/src/Lib/Lib.csproj"]),
            ("/repo/tests/Orphan/Orphan.csproj", []));

        IReadOnlyDictionary<string, IReadOnlyList<string>> dependents = LayoutInputs.DependentsOf(graph);

        Assert.Equal(["/repo/src/Lib/Lib.csproj"], dependents.Keys, StringComparer.Ordinal);
        Assert.False(dependents.ContainsKey("/repo/src/App/App.csproj"));
        Assert.False(dependents.ContainsKey("/repo/tests/Orphan/Orphan.csproj"));
    }

    [Fact]
    public void DependentsOf_ListsDependentsOrdinallySortedAndOnce()
    {
        ProjectGraph graph = Graph(
            ("/repo/src/Lib/Lib.csproj", []),
            ("/repo/src/b/B.csproj", ["/repo/src/Lib/Lib.csproj", "/repo/src/Lib/Lib.csproj"]),
            ("/repo/src/Z/Z.csproj", ["/repo/src/Lib/Lib.csproj"]),
            ("/repo/src/a/A.csproj", ["/repo/src/Lib/Lib.csproj"]));

        IReadOnlyList<string> dependents = LayoutInputs.DependentsOf(graph)["/repo/src/Lib/Lib.csproj"];

        Assert.Equal(["/repo/src/Z/Z.csproj", "/repo/src/a/A.csproj", "/repo/src/b/B.csproj"], dependents);
    }

    [Fact]
    public void DependentsOf_KeysAndValuesAreNormalizedFullPaths()
    {
        ProjectGraph graph = Graph(
            ("/repo/src/App/App.csproj", ["/repo/src/App/../Lib/Lib.csproj"]),
            ("/repo/src/Lib/Lib.csproj", []));

        IReadOnlyDictionary<string, IReadOnlyList<string>> dependents = LayoutInputs.DependentsOf(graph);

        Assert.Equal(["/repo/src/App/App.csproj"], dependents["/repo/src/Lib/Lib.csproj"]);
    }

    [Fact]
    public void DependentsOf_IncludesAReferencedProjectOutsideTheGraphsOwnList()
    {
        // A referenced project the graph never read as a node of its own still has its dependents.
        ProjectGraph graph = Graph(("/repo/tests/App.Tests/App.Tests.csproj", ["/repo/tests/Support/Support.csproj"]));

        IReadOnlyDictionary<string, IReadOnlyList<string>> dependents = LayoutInputs.DependentsOf(graph);

        Assert.Equal(["/repo/tests/App.Tests/App.Tests.csproj"], dependents["/repo/tests/Support/Support.csproj"]);
    }

    [Fact]
    public void DependentsOf_EmptyGraph_IsEmpty()
        => Assert.Empty(LayoutInputs.DependentsOf(Graph()));

    [Fact]
    public void DependentsOf_NullGraph_Throws()
        => Assert.Throws<ArgumentNullException>(() => LayoutInputs.DependentsOf(null!));

    // ---- Merge ----

    [Fact]
    public void Merge_UnitesTheEdgesOfAllGraphs()
    {
        ProjectGraph first = Graph(
            ("/repo/src/Lib/Lib.csproj", []),
            ("/repo/tests/Lib.Tests/Lib.Tests.csproj", ["/repo/src/Lib/Lib.csproj", "/repo/tests/Support/Support.csproj"]));
        ProjectGraph second = Graph(
            ("/repo/tests/Support/Support.csproj", ["/repo/tests/Deep/Deep.csproj"]),
            ("/repo/tests/Lib.Tests/Lib.Tests.csproj", ["/repo/tests/Other/Other.csproj"]));

        ProjectGraph merged = LayoutInputs.Merge(first, [second]);

        Assert.Equal(
            ["/repo/src/Lib/Lib.csproj", "/repo/tests/Lib.Tests/Lib.Tests.csproj", "/repo/tests/Support/Support.csproj"],
            merged.Projects.Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
        Assert.Equal(
            ["/repo/src/Lib/Lib.csproj", "/repo/tests/Other/Other.csproj", "/repo/tests/Support/Support.csproj"],
            merged.DirectReferences("/repo/tests/Lib.Tests/Lib.Tests.csproj"));
        Assert.Equal(["/repo/tests/Deep/Deep.csproj"], merged.DirectReferences("/repo/tests/Support/Support.csproj"));
    }

    [Fact]
    public void Merge_ListsAReferenceOnceAndOrdinallySorted()
    {
        ProjectGraph first = Graph(("/repo/src/App/App.csproj", ["/repo/src/b/B.csproj", "/repo/src/Z/Z.csproj"]));
        ProjectGraph second = Graph(("/repo/src/App/App.csproj", ["/repo/src/Z/Z.csproj", "/repo/src/a/A.csproj"]));
        ProjectGraph third = Graph(("/repo/src/App/App.csproj", ["/repo/src/a/A.csproj", "/repo/src/b/B.csproj"]));

        ProjectGraph merged = LayoutInputs.Merge(first, [second, third]);

        Assert.Equal(
            ["/repo/src/Z/Z.csproj", "/repo/src/a/A.csproj", "/repo/src/b/B.csproj"],
            merged.DirectReferences("/repo/src/App/App.csproj"));
    }

    [Fact]
    public void Merge_KeepsProjectsWithoutReferences()
    {
        string[] leaves = ["/repo/src/Lib/Lib.csproj", "/repo/tests/Deep/Deep.csproj"];

        ProjectGraph merged = LayoutInputs.Merge(Graph((leaves[0], [])), [Graph((leaves[1], []))]);

        Assert.All(leaves, leaf =>
        {
            Assert.True(merged.Contains(leaf));
            Assert.Empty(merged.DirectReferences(leaf));
        });
    }

    [Fact]
    public void Merge_NoOtherGraphs_KeepsTheFirstGraphsEdges()
    {
        ProjectGraph first = Graph(
            ("/repo/src/Lib/Lib.csproj", []),
            ("/repo/src/App/App.csproj", ["/repo/src/Lib/Lib.csproj"]));

        ProjectGraph merged = LayoutInputs.Merge(first, []);

        Assert.Equal(["/repo/src/Lib/Lib.csproj"], merged.DirectReferences("/repo/src/App/App.csproj"));
        Assert.Equal(["/repo/src/App/App.csproj", "/repo/src/Lib/Lib.csproj"], merged.Projects.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void Merge_DependentsOfAProjectOnlyAnExtraGraphReferences_AreInTheDependentsMap()
    {
        // tests/Deep is referenced only by tests/Support, which only the second graph read.
        ProjectGraph first = Graph(("/repo/tests/Lib.Tests/Lib.Tests.csproj", ["/repo/tests/Support/Support.csproj"]));
        ProjectGraph second = Graph(
            ("/repo/tests/Support/Support.csproj", ["/repo/tests/Deep/Deep.csproj"]),
            ("/repo/tests/Deep/Deep.csproj", []));

        Assert.False(LayoutInputs.DependentsOf(first).ContainsKey("/repo/tests/Deep/Deep.csproj"));

        IReadOnlyDictionary<string, IReadOnlyList<string>> dependents = LayoutInputs.DependentsOf(LayoutInputs.Merge(first, [second]));

        Assert.Equal(["/repo/tests/Support/Support.csproj"], dependents["/repo/tests/Deep/Deep.csproj"]);
        Assert.Equal(["/repo/tests/Lib.Tests/Lib.Tests.csproj"], dependents["/repo/tests/Support/Support.csproj"]);
    }

    [Fact]
    public void Merge_DoesNotChangeTheInputGraphs()
    {
        ProjectGraph first = Graph(("/repo/src/App/App.csproj", ["/repo/src/Lib/Lib.csproj"]));
        ProjectGraph second = Graph(("/repo/src/App/App.csproj", ["/repo/src/Other/Other.csproj"]));

        _ = LayoutInputs.Merge(first, [second]);

        Assert.Equal(["/repo/src/Lib/Lib.csproj"], first.DirectReferences("/repo/src/App/App.csproj"));
        Assert.Equal(["/repo/src/Other/Other.csproj"], second.DirectReferences("/repo/src/App/App.csproj"));
    }

    [Fact]
    public void Merge_NullArguments_Throw()
    {
        _ = Assert.Throws<ArgumentNullException>(() => LayoutInputs.Merge(null!, []));
        _ = Assert.Throws<ArgumentNullException>(() => LayoutInputs.Merge(Graph(), null!));
    }
}
