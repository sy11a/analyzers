using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The CALL SITE of the analyzer-edge narrowing (#1196): `AffectedRunPlanner.Plan` hands the run's graph and
// graph run dir to `CommonSteps.SelectAffectedTestProjects`. The rows of AnalyzerEdgeSelectionTests reach the seam with
// a graph they pass themselves, so a call site that dropped the graph would leave them green. This row goes through the
// call site (`AffectedRunPlanner.Plan`, called directly like CheckCommandPolicyOnlyTests does) on the path that returns before any
// build or test run: one project with an invalid tier sends the run to the early report, and the report on stdout shows
// what the call site selected and the lines it carried.
//
// The fixture: `Rules` (an analyzer project) changed; `Edge.Tests` reaches it only through the props analyzer reference,
// `Real.Tests` references it itself.
[Collection(ConsoleCollection.Name)]
public sealed class CheckCommandAnalyzerEdgeTests : IDisposable
{
    private static readonly string[] _dependents = ["Broken.Tests", "Edge.Tests", "Real.Tests"];

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string TestPathOf(string name) => _temp.Combine("tests", name, name + ".csproj");

    private string RulesPath => _temp.Combine("src", "Rules", "Rules.csproj");

    private static string GraphFile(string name) => Path.Combine("run", "graph", name);

    private void WriteFacts(string name, string tier)
    {
        _ = _temp.WriteFile(
            GraphFile(name + ".test.txt"),
            $"project={TestPathOf(name)}\nisTestProject=true\ntier={tier}\ntargetPath={_temp.Combine("tests", name, "bin", name + ".dll")}\n");

        // The project declares no repository read: its evidence is a `.reads.txt` with the project line only. A project without one has unknown
        // reads, and the declared-read widening (#1233) adds it back to the run.
        _ = _temp.WriteFile(GraphFile(name + ".reads.txt"), TestPathOf(name) + "\n");
    }

    private void WriteAnalyzerEdges(string project, params string[] edges)
        => _ = _temp.WriteFile(GraphFile(Path.GetFileNameWithoutExtension(project) + ".anaedge.txt"), string.Concat(edges.Prepend(project).Select(line => line + "\n")));

    private ProjectGraph Graph()
    {
        return new(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [RulesPath] = [],
            [TestPathOf("Edge.Tests")] = [RulesPath],
            [TestPathOf("Real.Tests")] = [RulesPath],
            [TestPathOf("Broken.Tests")] = [RulesPath],
        });
    }

    private AffectedSelection TodaysSelection()
    {
        return new(
            AffectedKind.Projects,
            [
                new SelectedProject("Rules", RulesPath, SelectionReason.Changed, Via: null),
                .. _dependents.Select(name => new SelectedProject(name, TestPathOf(name), SelectionReason.Dependent, Via: "Rules")),
            ],
            FullReason: null);
    }

    private static TestChangeAnalysis NoTestChanges() => NoChangeInputs.Analysis();

    private (int ExitCode, string[] StdoutLines) RunCallSite()
    {
        WriteFacts("Edge.Tests", "small");
        WriteFacts("Real.Tests", "small");
        WriteFacts("Broken.Tests", "bogus");
        WriteAnalyzerEdges(RulesPath);
        WriteAnalyzerEdges(TestPathOf("Edge.Tests"), RulesPath);
        WriteAnalyzerEdges(TestPathOf("Real.Tests"));
        WriteAnalyzerEdges(TestPathOf("Broken.Tests"));

        ChangeSet changeSet = new("origin/master", "abc123def456", ["src/Rules/Rule.cs"]);
        ProjectGraph graph = Graph();
        AffectedContext context = new(_temp.Combine("graph-target"), _temp.Combine("targets.txt"), changeSet, NoTestChanges(), graph);

        TextWriter original = Console.Out;
        using StringWriter captured = new();
        Console.SetOut(captured);
        try
        {
            AffectedRunPlan plan = AffectedRunPlanner.Plan(
                context, TodaysSelection(), graph, _temp.Combine("run"), _temp.Combine("out", "check.sarif"), _temp.Path);
            int exitCode = Assert.NotNull(plan.ReportedExitCode);
            return (exitCode, captured.ToString().Split(Environment.NewLine));
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    // The call site hands the graph and its run dir to the seam: the report keeps the project with a real reference,
    // drops the one reached only through the analyzer edge, and names it. A call site that dropped the graph reports
    // both projects and no line.
    [Fact]
    public void CallSite_AnalyzerChange_ReportsTheNarrowedSelectionAndTheDroppedProject()
    {
        (int exitCode, string[] lines) = RunCallSite();

        Assert.Equal(2, exitCode);
        Assert.DoesNotContain(lines, line => line.StartsWith("- `Edge.Tests`", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("- `Real.Tests`", StringComparison.Ordinal));
        Assert.Equal(
            ["analyzer-edge only: Edge.Tests (reached only through Directory.Build.props analyzer reference Rules)"],
            [.. lines.Where(line => line.StartsWith("analyzer-edge only:", StringComparison.Ordinal))]);
    }
}
