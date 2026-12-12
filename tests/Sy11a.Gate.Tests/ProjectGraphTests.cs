using Sy11a.Gate.Affected;

namespace Sy11a.Gate.Tests;

public sealed class ProjectGraphTests
{
    private const string Lib = "/r/src/Lib/Lib.csproj";
    private const string Mid = "/r/src/Mid/Mid.csproj";
    private const string App = "/r/src/App/App.csproj";
    private const string Outside = "/r/src/Outside/Outside.csproj";

    private static ProjectGraph Graph(params (string Project, string[] References)[] edges) =>
        new(edges.ToDictionary(e => e.Project, e => (IReadOnlyList<string>)e.References, StringComparer.Ordinal));

    [Fact]
    public void DirectDependents_AreOrdinalSortedWhateverTheInputOrder()
    {
        ProjectGraph graph = Graph((Mid, [Lib]), (App, [Lib]), (Lib, []));

        Assert.Equal([App, Mid], graph.DirectDependents(Lib));
        Assert.Empty(graph.DirectDependents(App));
    }

    [Fact]
    public void TransitiveDependents_FollowReverseReferences()
    {
        ProjectGraph graph = Graph((Lib, []), (Mid, [Lib]), (App, [Mid]));

        Assert.Equal([App, Mid], graph.TransitiveDependents(Lib).Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal([App], graph.TransitiveDependents(Mid));
        Assert.Empty(graph.TransitiveDependents(App));
    }

    [Fact]
    public void TransitiveDependents_TerminateOnCycles()
    {
        ProjectGraph graph = Graph((Lib, [Mid]), (Mid, [Lib]));

        Assert.Equal([Lib, Mid], graph.TransitiveDependents(Lib).Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void Contains_IsTheSolutionProjectsIsKnown_AlsoCoversReferencedOutsiders()
    {
        ProjectGraph graph = Graph((Lib, [Outside]));

        Assert.True(graph.Contains(Lib));
        Assert.False(graph.Contains(Outside));
        Assert.True(graph.IsKnown(Lib));
        Assert.True(graph.IsKnown(Outside));
        Assert.False(graph.IsKnown("/r/src/Nope/Nope.csproj"));
        Assert.Equal([Lib], graph.DirectDependents(Outside));
    }

    [Fact]
    public void DuplicateEdges_AreMerged()
    {
        ProjectGraph graph = Graph((App, [Lib, Lib, Lib]), (Lib, []));

        Assert.Equal([App], graph.DirectDependents(Lib));
        Assert.Equal([App], graph.TransitiveDependents(Lib));
    }
}
