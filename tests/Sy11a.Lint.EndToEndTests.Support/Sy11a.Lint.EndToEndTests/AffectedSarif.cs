using System.Text.Json.Nodes;
using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// What the affected-mode tests read from a run's SARIF.
/// </summary>
public static class AffectedSarif
{
    public static JsonNode[] SelectedProjects(ToolRun run) =>
        [.. Prop(run.Sarif, "sy11a.selectedProjects")!.AsArray().Select(n => n!)];

    public static void AssertNoNotBuiltProblem(ToolRun run) =>
        Assert.DoesNotContain(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-NOTBUILT");
}
