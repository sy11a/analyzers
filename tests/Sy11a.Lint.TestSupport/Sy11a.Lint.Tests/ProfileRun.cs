using System.Text.Json.Nodes;

namespace Sy11a.Lint.Tests;

/// <summary>
/// One <c>check --changed</c> run and the JSON report it wrote.
/// </summary>
public sealed record ProfileRun(ToolRun Run, string JsonPath, JsonNode Report)
{
    public string Status => (string)Report["status"]!;

    public int ChangedFiles => (int)Report["changedFiles"]!;

    public int UnchangedFileFindings => (int)Report["unchangedFileFindings"]!;

    internal JsonNode[] Failing => Findings("failing");

    internal JsonNode[] Nearby => Findings("nearby");

    /// <summary>
    /// The warn-effect findings on the change (0006 step 4); the report omits the key when there are none.
    /// </summary>
    internal JsonNode[] Warnings => Report["warnings"] is JsonArray warnings ? [.. warnings.Select(n => n!)] : [];

    internal JsonNode[] Bypasses => Findings("bypasses");

    internal JsonNode[] Problems => [.. Report["problems"]!.AsArray().Select(n => n!)];

    public void AssertExit(int expected) => Run.AssertExit(expected);

    /// <summary>
    /// Exit 0, status "clean" and no failing finding.
    /// </summary>
    public void AssertClean()
    {
        AssertExit(0);
        Assert.Equal("clean", Status);
        Assert.Empty(Failing);
    }

    public void AssertErrorWithProblem(string id, string messagePart)
    {
        AssertExit(2);
        Assert.Equal("error", Status);
        Assert.True(
            Problems.Any(p => (string)p["id"]! == id && ((string)p["message"]!).Contains(messagePart, StringComparison.Ordinal)),
            $"expected a {id} problem containing '{messagePart}', got: " + string.Join('\n', Problems.Select(p => p.ToJsonString())));
    }

    /// <summary>
    /// A warning carries the kind of its rule and the effect "warn".
    /// </summary>
    public static bool IsWarnEffect(JsonNode finding) => (string?)finding["effect"] is "warn" && (string?)finding["kind"] is "quality" or "consistency";

    public static string RuleOf(JsonNode finding) => (string)finding["ruleId"]!;

    public static string PathOf(JsonNode finding) => (string)finding["path"]!;

    public static int LineOf(JsonNode finding) => (int)finding["startLine"]!;

    public string Describe() => Run.Describe() + Environment.NewLine + Report.ToJsonString();

    private JsonNode[] Findings(string name) => [.. Report[name]!.AsArray().Select(n => n!)];
}
