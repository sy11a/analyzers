using System.Text.Json;

namespace Sy11a.Git.Tests;

/// <summary>
/// The SARIF file a run wrote.
/// </summary>
internal sealed class SarifFile
{
    private SarifFile(string text) => Text = text;

    public string Text { get; }

    public static SarifFile Read(string path) => new(File.ReadAllText(path));

    public int ResultCount
    {
        get
        {
            using JsonDocument document = JsonDocument.Parse(Text);
            return document.RootElement.GetProperty("runs")[0].GetProperty("results").GetArrayLength();
        }
    }

    public string ToolName
    {
        get
        {
            using JsonDocument document = JsonDocument.Parse(Text);
            return document.RootElement.GetProperty("runs")[0].GetProperty("tool").GetProperty("driver").GetProperty("name").GetString()!;
        }
    }

    /// <summary>
    /// The ref the run compared against (<c>sy11a.base.ref</c> of the invocation), or null when the report has none.
    /// </summary>
    public string? BaseRef => BaseProperty("ref");

    /// <summary>
    /// The sha the run compared against (<c>sy11a.base.sha</c> of the invocation), or null when the report has none.
    /// </summary>
    public string? BaseSha => BaseProperty("sha");

    private string? BaseProperty(string name)
    {
        using JsonDocument document = JsonDocument.Parse(Text);
        JsonElement properties = document.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0].GetProperty("properties");
        return properties.TryGetProperty("sy11a.base", out JsonElement runBase) && runBase.TryGetProperty(name, out JsonElement value)
            ? value.GetString()
            : null;
    }

    /// <summary>
    /// The rule id and the <c>sy11a.subject</c>, <c>sy11a.subjectLine</c> and <c>sy11a.fix.safety</c> of the first result.
    /// </summary>
    public (string RuleId, string? Subject, int? SubjectLine, string? FixSafety) FirstResult
    {
        get
        {
            using JsonDocument document = JsonDocument.Parse(Text);
            JsonElement result = document.RootElement.GetProperty("runs")[0].GetProperty("results")[0];
            JsonElement properties = result.GetProperty("properties");
            return (
                result.GetProperty("ruleId").GetString()!,
                properties.GetProperty("sy11a.subject").GetString(),
                properties.GetProperty("sy11a.subjectLine").GetInt32(),
                properties.GetProperty("sy11a.fix.safety").GetString());
        }
    }

    /// <summary>
    /// The rule id of every result, in report order.
    /// </summary>
    public IReadOnlyList<string> RuleIds
    {
        get
        {
            using JsonDocument document = JsonDocument.Parse(Text);
            JsonElement results = document.RootElement.GetProperty("runs")[0].GetProperty("results");
            return [.. results.EnumerateArray().Select(result => result.GetProperty("ruleId").GetString()!)];
        }
    }

    /// <summary>
    /// The kind and the message of every <c>sy11a.advisory</c> row of the run, in report order.
    /// </summary>
    public IReadOnlyList<(string Kind, string Message)> AdvisoryRows
    {
        get
        {
            using JsonDocument document = JsonDocument.Parse(Text);
            List<(string Kind, string Message)> rows = [];
            CollectAdvisory(document.RootElement, rows);
            return rows;
        }
    }

    /// <summary>
    /// The rule id of every <c>sy11a.notChecked</c> row of the run, in report order.
    /// </summary>
    public IReadOnlyList<string> NotCheckedRuleIds
    {
        get
        {
            using JsonDocument document = JsonDocument.Parse(Text);
            JsonElement properties = document.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0].GetProperty("properties");
            if (!properties.TryGetProperty("sy11a.notChecked", out JsonElement rows))
            {
                return [];
            }

            return [.. rows.EnumerateArray().Select(row => row.GetProperty("ruleId").GetString()!)];
        }
    }

    public IReadOnlyList<string> ProblemIds
    {
        get
        {
            using JsonDocument document = JsonDocument.Parse(Text);
            JsonElement invocation = document.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0];
            if (!invocation.TryGetProperty("toolExecutionNotifications", out JsonElement notifications))
            {
                return [];
            }

            return [.. notifications.EnumerateArray().Select(n => n.GetProperty("descriptor").GetProperty("id").GetString()!)];
        }
    }

    /// <summary>
    /// The values of every <c>sy11a.projects</c> and <c>sy11a.targetFrameworks</c> array in the file: the gate has no
    /// projects, so a result must not carry any.
    /// </summary>
    public IReadOnlyList<string> ProjectAndFrameworkValues
    {
        get
        {
            using JsonDocument document = JsonDocument.Parse(Text);
            JsonElement results = document.RootElement.GetProperty("runs")[0].GetProperty("results");
            List<string> values = [];
            foreach (JsonElement result in results.EnumerateArray())
            {
                JsonElement properties = result.GetProperty("properties");
                foreach (string name in new[] { "sy11a.projects", "sy11a.targetFrameworks" })
                {
                    values.AddRange(properties.GetProperty(name).EnumerateArray().Select(v => v.GetString()!));
                }
            }

            return values;
        }
    }

    private static void CollectAdvisory(JsonElement element, List<(string Kind, string Message)> rows)
    {
        if (element.ValueKind is JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                CollectAdvisory(item, rows);
            }

            return;
        }

        if (element.ValueKind is not JsonValueKind.Object)
        {
            return;
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.Name is "sy11a.advisory")
            {
                rows.AddRange(property.Value.EnumerateArray().Select(
                    static row => (row.GetProperty("kind").GetString()!, row.GetProperty("message").GetString()!)));
                continue;
            }

            CollectAdvisory(property.Value, rows);
        }
    }
}
