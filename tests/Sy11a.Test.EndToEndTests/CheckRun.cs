using System.Globalization;
using System.Text.Json.Nodes;

namespace Sy11a.Test.EndToEndTests;

/// <summary>
/// One finished `sy11a-test check` process: its exit code, its output and the SARIF it was told to write.
/// </summary>
internal sealed record CheckRun(string CommandLine, int ExitCode, string Output, string Error, string SarifPath)
{
    public string Describe() =>
        $"{CommandLine}{Environment.NewLine}exit {ExitCode.ToString(CultureInfo.InvariantCulture)}{Environment.NewLine}stdout:{Environment.NewLine}{Output}{Environment.NewLine}stderr:{Environment.NewLine}{Error}";

    public JsonNode LoadSarif()
    {
        Assert.True(File.Exists(SarifPath), "no SARIF written." + Environment.NewLine + Describe());
        return JsonNode.Parse(File.ReadAllText(SarifPath))!;
    }

    /// <summary>
    /// The SARIF results of one rule, in report order.
    /// </summary>
    public IReadOnlyList<JsonNode> Results(string ruleId)
    {
        JsonArray results = LoadSarif()["runs"]![0]!["results"]!.AsArray();
        return [.. results.Select(r => r!).Where(r => (string?)r["ruleId"] == ruleId)];
    }

    public static string Level(JsonNode result) => (string)result["level"]!;

    public static string Message(JsonNode result) => (string)result["message"]!["text"]!;

    public static string Uri(JsonNode result) => (string)result["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"]!;
}
