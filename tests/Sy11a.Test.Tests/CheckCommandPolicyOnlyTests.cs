using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The CALL SITE of the policy-only narrowing (#1126): `AffectedRunPlanner.Plan` takes the change set from the
// command and hands it to `CommonSteps.SelectAffectedTestProjects`. The rows of PolicyOnlySelectionTests reach the seam
// with a change set they pass themselves, so a call site that dropped `changeSet.ChangedFiles` would leave them green.
// This row goes through the call site itself (`AffectedRunPlanner.Plan`, called directly), with a
// policy-only change set, on the path that returns before any build or test run: the graph run directory holds five
// Lint test projects (today's selection) and one project with an invalid tier, whose problem sends the run to the early
// report. The report on stdout then shows what the call site selected and the policy-only line it carried.
[Collection(ConsoleCollection.Name)]
public sealed class CheckCommandPolicyOnlyTests : IDisposable
{
    private const string ProfileOptions = "src/Sy11a.Analyzers/policy/profile-options.json";

    private static readonly string[] _lintChain = ["Sy11a.Lint.Tests", "Sy11a.Lint.SmallTests", "Sy11a.Lint.EndToEndTests.Affected", "Sy11a.Lint.EndToEndTests.Check", "Sy11a.Lint.EndToEndTests.Profile"];

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string ProjectPathOf(string name) => _temp.Combine("tests", name, name + ".csproj");

    private void WriteFacts(string name, string tier)
    {
        _ = _temp.WriteFile(
            Path.Combine("run", "graph", name + ".test.txt"),
            $"project={ProjectPathOf(name)}\nisTestProject=true\ntier={tier}\ntargetPath={_temp.Combine("tests", name, "bin", name + ".dll")}\n");

        // The project declares no repository read: its evidence is a `.reads.txt` with the project line only. A project without one has unknown
        // reads, and the declared-read widening (#1233) adds it back to the run.
        _ = _temp.WriteFile(Path.Combine("run", "graph", name + ".reads.txt"), ProjectPathOf(name) + "\n");
    }

    private AffectedSelection TodaysSelection()
    {
        return new(
            AffectedKind.Projects,
            [.. _lintChain.Append("Broken.Tests").Select(name => new SelectedProject(name, ProjectPathOf(name), SelectionReason.Dependent, Via: "Sy11a.Analyzers"))],
            FullReason: null);
    }

    private static TestChangeAnalysis NoTestChanges() => NoChangeInputs.Analysis();

    private (int ExitCode, string[] StdoutLines) RunCallSite(IReadOnlyList<string> changedFiles)
    {
        foreach (string name in _lintChain)
        {
            WriteFacts(name, "small");
        }

        WriteFacts("Broken.Tests", "bogus");

        ChangeSet changeSet = new("origin/master", "abc123def456", changedFiles);
        ProjectGraph graph = new(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal));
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

    // A policy-only change set: the call site hands it to the seam, the report names the Lint chain project that owns the
    // path (and not the other four) and carries the policy-only line. A call site that dropped the change set reports all
    // five projects and no line.
    [Fact]
    public void CallSite_PolicyOnlyChangeSet_ReportsTheNarrowedSelectionAndThePolicyOnlyLine()
    {
        (int exitCode, string[] lines) = RunCallSite([ProfileOptions]);

        Assert.Equal(2, exitCode);
        Assert.Equal(
            ["- `Sy11a.Lint.Tests` (via `Sy11a.Analyzers`)"],
            [.. lines.Where(line => line.StartsWith("- `Sy11a.Lint.", StringComparison.Ordinal))]);
        Assert.Equal(
            ["policy-only change: 1 projects instead of 5"],
            [.. lines.Where(line => line.StartsWith("policy-only change:", StringComparison.Ordinal))]);
    }

    // The same call site with a change set that is not policy-only keeps today's selection: the five Lint projects and
    // no policy-only line.
    [Fact]
    public void CallSite_ChangeSetThatIsNotPolicyOnly_ReportsTodaysSelectionAndNoLine()
    {
        (int exitCode, string[] lines) = RunCallSite([ProfileOptions, "src/Sy11a.Lint/Program.cs"]);

        Assert.Equal(2, exitCode);
        Assert.Equal(
            [
                "- `Sy11a.Lint.EndToEndTests.Affected` (via `Sy11a.Analyzers`)",
                "- `Sy11a.Lint.EndToEndTests.Check` (via `Sy11a.Analyzers`)",
                "- `Sy11a.Lint.EndToEndTests.Profile` (via `Sy11a.Analyzers`)",
                "- `Sy11a.Lint.SmallTests` (via `Sy11a.Analyzers`)",
                "- `Sy11a.Lint.Tests` (via `Sy11a.Analyzers`)",
            ],
            [.. lines.Where(line => line.StartsWith("- `Sy11a.Lint.", StringComparison.Ordinal)).Order(StringComparer.Ordinal)]);
        Assert.DoesNotContain(lines, line => line.StartsWith("policy-only change:", StringComparison.Ordinal));
    }
}
