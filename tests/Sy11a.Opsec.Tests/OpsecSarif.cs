using System.Text.Json;

namespace Sy11a.Opsec.Tests;

/// <summary>
/// The SARIF file a run wrote, read back: its results and every string it holds (unescaped from JSON and
/// from the URI encoding of the paths) for the leak rows of R-041. The problem ids come from the git gate's SarifFile, linked.
/// </summary>
internal sealed class OpsecSarif
{
    private OpsecSarif(string text) => Text = text;

    public string Text { get; }

    public static OpsecSarif Read(string path) => new(File.ReadAllText(path));

    /// <summary>
    /// Every result: the rule id, the artifact uri (unescaped), the start line and column, and the message.
    /// </summary>
    public IReadOnlyList<(string RuleId, string Uri, int Line, int Column, string Message)> Results
    {
        get
        {
            using JsonDocument document = JsonDocument.Parse(Text);
            JsonElement results = document.RootElement.GetProperty("runs")[0].GetProperty("results");
            List<(string, string, int, int, string)> rows = [];
            foreach (JsonElement result in results.EnumerateArray())
            {
                JsonElement location = result.GetProperty("locations")[0].GetProperty("physicalLocation");
                JsonElement region = location.GetProperty("region");
                rows.Add((
                    result.GetProperty("ruleId").GetString()!,
                    Uri.UnescapeDataString(location.GetProperty("artifactLocation").GetProperty("uri").GetString()!),
                    region.GetProperty("startLine").GetInt32(),
                    region.TryGetProperty("startColumn", out JsonElement column) ? column.GetInt32() : 0,
                    result.GetProperty("message").GetProperty("text").GetString()!));
            }

            return rows;
        }
    }

    /// <summary>
    /// The uri of the SRCROOT base (originalUriBaseIds), as the file spells it.
    /// </summary>
    public string SourceRoot => RunString("originalUriBaseIds", "SRCROOT", "uri");

    /// <summary>
    /// Every property name and string value of the document, each also URI-unescaped: what a reader of the file could see.
    /// </summary>
    public IReadOnlyList<string> AllStrings
    {
        get
        {
            using JsonDocument document = JsonDocument.Parse(Text);
            List<string> strings = [];
            Collect(document.RootElement, strings);
            return [.. strings, .. strings.Select(static text => Uri.UnescapeDataString(text))];
        }
    }

    // The string at the property path under the first run.
    private string RunString(params string[] path)
    {
        using JsonDocument document = JsonDocument.Parse(Text);
        JsonElement element = document.RootElement.GetProperty("runs")[0];
        foreach (string name in path)
        {
            element = element.GetProperty(name);
        }

        return element.GetString()!;
    }

    private static void Collect(JsonElement element, List<string> strings)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                {
                    foreach (JsonProperty property in element.EnumerateObject())
                    {
                        strings.Add(property.Name);
                        Collect(property.Value, strings);
                    }

                    break;
                }

            case JsonValueKind.Array:
                {
                    foreach (JsonElement item in element.EnumerateArray())
                    {
                        Collect(item, strings);
                    }

                    break;
                }

            case JsonValueKind.String:
                {
                    strings.Add(element.GetString()!);
                    break;
                }
        }
    }
}
