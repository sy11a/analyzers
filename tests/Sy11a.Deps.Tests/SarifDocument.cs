using System.Text.Json;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The SARIF file a run wrote.
/// </summary>
internal sealed class SarifDocument
{
    private SarifDocument(string text) => Text = text;

    public string Text { get; }

    public static SarifDocument Read(string path) => new(File.ReadAllText(path));

    public string ToolName
    {
        get
        {
            using JsonDocument document = JsonDocument.Parse(Text);
            return document.RootElement.GetProperty("runs")[0].GetProperty("tool").GetProperty("driver").GetProperty("name").GetString()!;
        }
    }

    public int ResultCount
    {
        get
        {
            using JsonDocument document = JsonDocument.Parse(Text);
            return document.RootElement.GetProperty("runs")[0].GetProperty("results").GetArrayLength();
        }
    }

    public IReadOnlyList<string> RuleIds
    {
        get
        {
            using JsonDocument document = JsonDocument.Parse(Text);
            JsonElement rules = document.RootElement.GetProperty("runs")[0].GetProperty("tool").GetProperty("driver").GetProperty("rules");
            return [.. rules.EnumerateArray().Select(rule => rule.GetProperty("id").GetString()!)];
        }
    }

    public IReadOnlyList<string> ProblemIds
        => Notifications(n => n.GetProperty("descriptor").GetProperty("id").GetString()!);

    public IReadOnlyList<string> ProblemMessages
        => Notifications(n => n.GetProperty("message").GetProperty("text").GetString()!);

    private IReadOnlyList<string> Notifications(Func<JsonElement, string> select)
    {
        using JsonDocument document = JsonDocument.Parse(Text);
        JsonElement invocation = document.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0];
        if (!invocation.TryGetProperty("toolExecutionNotifications", out JsonElement notifications))
        {
            return [];
        }

        return [.. notifications.EnumerateArray().Select(select)];
    }
}
