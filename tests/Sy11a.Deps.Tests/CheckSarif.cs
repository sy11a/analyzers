using System.Text.Json;

namespace Sy11a.Deps.Tests;

/// <summary>
/// What a <c>check</c> run's SARIF file says: the results with their places, the not-checked lines, the advisory signals and
/// the settings the repository moved away from their defaults.
/// </summary>
internal sealed class CheckSarif
{
    private CheckSarif(string text)
    {
        Text = text;
        using JsonDocument document = JsonDocument.Parse(text);
        JsonElement run = document.RootElement.GetProperty("runs")[0];
        Results = [.. run.GetProperty("results").EnumerateArray().Select(static e => ResultOf(e))];
        JsonElement properties = run.TryGetProperty("invocations", out JsonElement invocations)
            && invocations[0].TryGetProperty("properties", out JsonElement found)
            ? found
            : default;
        NotChecked = [.. Items(properties, "sy11a.notChecked").Select(item => new SarifNotChecked(Text0(item, "ruleId"), Text0(item, "reason")))];
        Advisory = [.. Items(properties, "sy11a.advisory").Select(static e => AdvisoryOf(e))];
        Settings = [.. Items(properties, "sy11a.settings").Select(item => new SarifSetting(Text0(item, "key"), Text0(item, "default"), Text0(item, "value")))];
    }

    public string Text { get; }

    public IReadOnlyList<SarifResult> Results { get; }

    public IReadOnlyList<SarifNotChecked> NotChecked { get; }

    public IReadOnlyList<SarifAdvisory> Advisory { get; }

    public IReadOnlyList<SarifSetting> Settings { get; }

    public static CheckSarif Read(string path) => new(File.ReadAllText(path));

    private static string Text0(JsonElement element, string name) => element.GetProperty(name).GetString()!;

    private static IEnumerable<JsonElement> Items(JsonElement properties, string name)
        => properties.ValueKind is JsonValueKind.Object && properties.TryGetProperty(name, out JsonElement items) ? items.EnumerateArray() : [];

    private static SarifResult ResultOf(JsonElement result)
    {
        JsonElement location = result.GetProperty("locations")[0].GetProperty("physicalLocation");
        int? line = location.TryGetProperty("region", out JsonElement region) && region.TryGetProperty("startLine", out JsonElement start)
            ? start.GetInt32()
            : null;
        return new SarifResult(
            Text0(result, "ruleId"),
            Text0(result, "level"),
            Text0(result.GetProperty("message"), "text"),
            Text0(location.GetProperty("artifactLocation"), "uri"),
            line);
    }

    private static SarifAdvisory AdvisoryOf(JsonElement item)
    {
        return new SarifAdvisory(
            Text0(item, "kind"),
            item.TryGetProperty("path", out JsonElement path) ? path.GetString() : null,
            item.TryGetProperty("line", out JsonElement line) ? line.GetInt32() : null,
            Text0(item, "message"));
    }
}
