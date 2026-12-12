using System.Text.Json.Nodes;

namespace Sy11a.Arch.Tests;

/// <summary>
/// Reads the fields of an arch report (<c>*-arch.json</c>) and of its findings, for tests that assert on them.
/// </summary>
public static class ReportJson
{
    /// <summary>
    /// The entries of the report list <paramref name="list"/> (<c>failing</c>, <c>nearby</c>, <c>problems</c>, ...).
    /// </summary>
    public static IReadOnlyList<JsonNode> Findings(JsonNode report, string list) => [.. report[list]!.AsArray().Select(f => f!)];

    /// <summary>
    /// The string value of <paramref name="property"/>.
    /// </summary>
    public static string Text(JsonNode node, string property) => node[property]!.GetValue<string>();

    /// <summary>
    /// The integer value of <paramref name="property"/>.
    /// </summary>
    public static int Number(JsonNode node, string property) => node[property]!.GetValue<int>();

    /// <summary>
    /// The one entry of the report's <c>problems</c>, asserted to carry the id <paramref name="id"/>.
    /// </summary>
    public static JsonNode OnlyProblem(JsonNode report, string id)
    {
        JsonNode problem = Assert.Single(Findings(report, "problems"));
        Assert.Equal(id, Text(problem, "id"));
        return problem;
    }
}
