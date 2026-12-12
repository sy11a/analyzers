using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class EnumeratePairsTests
{
    private const string ProdX = "/repo/src/ProdX/ProdX.csproj";
    private const string ProdY = "/repo/src/ProdY/ProdY.csproj";
    private const string ProdZ = "/repo/src/ProdZ/ProdZ.csproj";
    private const string Analyzer = "/repo/src/Analyzer/Analyzer.csproj";
    private const string Support = "/repo/src/Support/Support.csproj";

    private static readonly HashSet<string> _production = new([ProdX, ProdY, ProdZ, Analyzer], StringComparer.Ordinal);

    private static readonly Dictionary<string, IReadOnlySet<string>> _noAsmRefs = [with(StringComparer.Ordinal)];

    private static TestProject Test(string name, string tier)
    {
        Assert.True(TierLimits.TryGet(tier, out TestTierLimit limit));
        return new TestProject(name, $"/repo/src/{name}/{name}.csproj", $"src/{name}/{name}.csproj", "/x.dll", limit);
    }

    private static ProjectGraph Graph(params (string Project, string[] References)[] edges)
        => new(edges.ToDictionary(e => e.Project, e => (IReadOnlyList<string>)e.References, StringComparer.Ordinal));

    private static Dictionary<string, IReadOnlySet<string>> AsmRefs(params (TestProject Test, string[] References)[] entries)
    {
        return entries.ToDictionary(
            e => e.Test.ProjectPath,
            e => (IReadOnlySet<string>)new HashSet<string>(e.References, StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    private static List<(string Test, string Production)> Pairs(
        IReadOnlyList<TestProject> kept,
        ProjectGraph graph,
        IReadOnlySet<string> production,
        IReadOnlyDictionary<string, IReadOnlySet<string>>? asmRefs = null)
        => [.. MutateCommand.EnumeratePairs(kept, graph, production, asmRefs ?? _noAsmRefs).Select(p => (p.Test.Name, p.ProductionPath))];

    [Fact]
    public void EnumeratePairs_OrdersBySmallBeforeMediumThenByPath_AndYieldsOnlyDirectProductionReferences()
    {
        TestProject mediumB = Test("B.Tests", "medium");
        TestProject smallA = Test("A.Tests", "small");
        TestProject smallC = Test("C.Tests", "small");
        ProjectGraph graph = Graph(
            (mediumB.ProjectPath, [ProdX, smallA.ProjectPath, Support]),
            (smallA.ProjectPath, [ProdY, ProdX, Support, mediumB.ProjectPath]),
            (smallC.ProjectPath, [ProdX]),
            (ProdX, [ProdZ]));

        List<(string Test, string Production)> pairs = Pairs([mediumB, smallA, smallC], graph, _production);

        Assert.Equal(
            [("A.Tests", ProdX), ("A.Tests", ProdY), ("C.Tests", ProdX), ("B.Tests", ProdX)],
            pairs);
    }

    [Fact]
    public void EnumeratePairs_ProductionProjectReferencedByTwoTestProjects_YieldsOnePairPerTestProject()
    {
        TestProject smallA = Test("A.Tests", "small");
        TestProject smallC = Test("C.Tests", "small");
        ProjectGraph graph = Graph(
            (smallA.ProjectPath, [ProdX]),
            (smallC.ProjectPath, [ProdX]));

        List<(string Test, string Production)> pairs = Pairs([smallC, smallA], graph, _production);

        Assert.Equal([("A.Tests", ProdX), ("C.Tests", ProdX)], pairs);
    }

    [Fact]
    public void EnumeratePairs_TestProjectWithoutProductionReferences_YieldsNothing()
    {
        TestProject smallA = Test("A.Tests", "small");
        TestProject unknown = Test("D.Tests", "small");
        ProjectGraph graph = Graph((smallA.ProjectPath, [Support]));

        Assert.Empty(Pairs([smallA, unknown], graph, _production));
        Assert.Empty(Pairs([], graph, _production));
    }

    // #246: the analyzer reference (ReferenceOutputAssembly="false") is in the graph but not in the asmref set.
    [Fact]
    public void EnumeratePairs_ProductionReferenceMissingFromTheAsmRefSet_IsDropped()
    {
        TestProject smallA = Test("A.Tests", "small");
        ProjectGraph graph = Graph((smallA.ProjectPath, [Analyzer, ProdX]));

        List<(string Test, string Production)> pairs = Pairs([smallA], graph, _production, AsmRefs((smallA, [ProdX])));

        Assert.Equal([("A.Tests", ProdX)], pairs);
    }

    [Fact]
    public void EnumeratePairs_EmptyAsmRefSet_DropsEveryPairOfThatTestProject()
    {
        TestProject smallA = Test("A.Tests", "small");
        ProjectGraph graph = Graph((smallA.ProjectPath, [Analyzer, ProdX]));

        Assert.Empty(Pairs([smallA], graph, _production, AsmRefs((smallA, []))));
    }

    // The Sy11a.Test.Tests -> Analyzers.Architecture shape: Directory.Build.props injects the project as an analyzer,
    // the test project references it again as an assembly, so the graph lists it twice and the asmref set once.
    [Fact]
    public void EnumeratePairs_ProjectBothInjectedAndReferencedAsAnAssembly_IsKeptOnce()
    {
        TestProject smallA = Test("A.Tests", "small");
        ProjectGraph graph = Graph((smallA.ProjectPath, [Analyzer, ProdX, Analyzer]));

        List<(string Test, string Production)> pairs = Pairs([smallA], graph, _production, AsmRefs((smallA, [Analyzer, ProdX])));

        Assert.Equal([("A.Tests", Analyzer), ("A.Tests", ProdX)], pairs);
    }

    // An older targets file wrote no asmref file: the test project gets every direct production reference.
    [Fact]
    public void EnumeratePairs_TestProjectAbsentFromTheAsmRefMap_FallsBackToAllDirectProductionReferences()
    {
        TestProject smallA = Test("A.Tests", "small");
        TestProject smallC = Test("C.Tests", "small");
        ProjectGraph graph = Graph(
            (smallA.ProjectPath, [Analyzer, ProdX, Support]),
            (smallC.ProjectPath, [Analyzer, ProdY]));

        List<(string Test, string Production)> pairs = Pairs([smallA, smallC], graph, _production, AsmRefs((smallC, [ProdY])));

        Assert.Equal([("A.Tests", Analyzer), ("A.Tests", ProdX), ("C.Tests", ProdY)], pairs);
    }

    // The filter only removes pairs: what is left is the unfiltered sequence without the analyzer pairs.
    [Fact]
    public void EnumeratePairs_WithAnAsmRefFilter_KeepsTheUnfilteredOrder()
    {
        TestProject mediumB = Test("B.Tests", "medium");
        TestProject smallA = Test("A.Tests", "small");
        TestProject smallC = Test("C.Tests", "small");
        ProjectGraph graph = Graph(
            (mediumB.ProjectPath, [Analyzer, ProdZ, ProdX]),
            (smallA.ProjectPath, [ProdY, Analyzer, ProdX]),
            (smallC.ProjectPath, [Analyzer, ProdX]));
        Dictionary<string, IReadOnlySet<string>> asmRefs = AsmRefs(
            (mediumB, [ProdX, ProdZ]),
            (smallA, [ProdX, ProdY]),
            (smallC, [ProdX]));

        List<(string Test, string Production)> unfiltered = Pairs([mediumB, smallC, smallA], graph, _production);
        List<(string Test, string Production)> pairs = Pairs([mediumB, smallC, smallA], graph, _production, asmRefs);

        Assert.Equal([.. unfiltered.Where(p => !string.Equals(p.Production, Analyzer, StringComparison.Ordinal))], pairs);
        Assert.Equal(
            [("A.Tests", ProdX), ("A.Tests", ProdY), ("C.Tests", ProdX), ("B.Tests", ProdX), ("B.Tests", ProdZ)],
            pairs);
    }

    // The map comes from AsmRefReader, which normalises the paths; the lookup must find a test project whose path
    // carries a `..` segment.
    [Fact]
    public void EnumeratePairs_TestProjectPathWithADotDotSegment_FindsItsNormalisedAsmRefEntry()
    {
        Assert.True(TierLimits.TryGet("small", out TestTierLimit limit));
        TestProject unnormalised = new("A.Tests", "/repo/src/Other/../A.Tests/A.Tests.csproj", "src/A.Tests/A.Tests.csproj", "/x.dll", limit);
        ProjectGraph graph = Graph(("/repo/src/A.Tests/A.Tests.csproj", [Analyzer, ProdX]));
        Dictionary<string, IReadOnlySet<string>> asmRefs = new(StringComparer.Ordinal)
        {
            ["/repo/src/A.Tests/A.Tests.csproj"] = new HashSet<string>([ProdX], StringComparer.Ordinal),
        };

        Assert.Equal([("A.Tests", ProdX)], Pairs([unnormalised], graph, _production, asmRefs));
    }
}
