using System.Globalization;
using System.Text.Json;

namespace Sy11a.Docs.Tests;

/// <summary>
/// One <c>check --full</c> of a fixture repository: the run and its SARIF, which is read before the fixture goes away. The classes that
/// use this join the console collection (see <see cref="DocsRun"/>).
/// </summary>
internal sealed record CheckedRepository(DocsRun Run, JsonDocument Sarif) : IDisposable
{
    public void Dispose() => Sarif.Dispose();

    /// <summary>
    /// The results of the SARIF as "rule path line", in the order of the report.
    /// </summary>
    public IReadOnlyList<string> Results() => [.. ResultElements().Select(result => string.Join(' ', RuleOf(result), PathOf(result), LineOf(result)))];

    /// <summary>
    /// The results of the SARIF as "rule path:line: message", in the order of the report.
    /// </summary>
    public IReadOnlyList<string> Messages()
        => [.. ResultElements().Select(result => RuleOf(result) + " " + PathOf(result) + ":" + LineOf(result) + ": " + result.GetProperty("message").GetProperty("text").GetString())];

    /// <summary>
    /// The paths of the results, in the order of the report.
    /// </summary>
    public IReadOnlyList<string> Paths() => [.. ResultElements().Select(result => PathOf(result))];

    /// <summary>
    /// The advisory signals of the run.
    /// </summary>
    public JsonElement Advisory() => DocsRun.Properties(Sarif).GetProperty("sy11a.advisory");

    /// <summary>
    /// The advisory signals of one kind as "kind path: message", or "kind path:line: message" for a signal with a line, in the order of the
    /// report.
    /// </summary>
    public IReadOnlyList<string> Signals(string kind)
        => [.. Advisory().EnumerateArray().Where(signal => signal.GetProperty("kind").GetString() == kind).Select(signal => SignalText(signal))];

    /// <summary>
    /// The run exited with the code a report of <paramref name="messages"/> has (zero for none, one otherwise) and its results are exactly
    /// <paramref name="messages"/> (see <see cref="Messages"/>), in the order of the report.
    /// </summary>
    public void AssertMessages(IEnumerable<string> messages)
    {
        string[] expected = [.. messages];
        Run.AssertExit(expected.Length is 0 ? 0 : 1);
        Assert.Equal(expected, Messages(), StringComparer.Ordinal);
    }

    /// <summary>
    /// The results of one rule are exactly <paramref name="messages"/> (see <see cref="Messages"/>), in the order of the report, and the run
    /// exited one when there are any. The results of other rules are not looked at.
    /// </summary>
    public void AssertRuleMessages(string ruleId, IEnumerable<string> messages)
    {
        string[] expected = [.. messages];
        if (expected.Length > 0)
        {
            Run.AssertExit(1);
        }

        Assert.Equal(expected, Messages().Where(message => message.StartsWith(ruleId + " ", StringComparison.Ordinal)), StringComparer.Ordinal);
    }

    private static string SignalText(JsonElement signal)
    {
        string line = signal.TryGetProperty("line", out JsonElement value) ? ":" + value.GetInt32().ToString(CultureInfo.InvariantCulture) : string.Empty;
        return signal.GetProperty("kind").GetString() + " " + signal.GetProperty("path").GetString() + line + ": " + signal.GetProperty("message").GetString();
    }

    private IEnumerable<JsonElement> ResultElements() => DocsRun.Results(Sarif).EnumerateArray();

    private static JsonElement Location(JsonElement result) => result.GetProperty("locations")[0].GetProperty("physicalLocation");

    private static string? RuleOf(JsonElement result) => result.GetProperty("ruleId").GetString();

    private static string PathOf(JsonElement result) => Location(result).GetProperty("artifactLocation").GetProperty("uri").GetString()!;

    private static string LineOf(JsonElement result)
        => Location(result).GetProperty("region").GetProperty("startLine").GetInt32().ToString(CultureInfo.InvariantCulture);
}
