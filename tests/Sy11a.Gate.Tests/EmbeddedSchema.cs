using System.Text.Json;
using Json.Schema;
using Sy11a.Gate.Settings;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The schema the gate ships, loaded once, for the tests that compare it with the loader.
/// </summary>
internal static class EmbeddedSchema
{
    private static readonly Lazy<string> _text = new(() => ReadText());

    private static readonly Lazy<JsonSchema> _schema = new(() => JsonSchema.FromText(_text.Value));

    private static readonly EvaluationOptions _listOutput = new() { OutputFormat = OutputFormat.List };

    public static string Text => _text.Value;

    public static bool Passes(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return _schema.Value.Evaluate(document.RootElement, _listOutput).IsValid;
    }

    private static string ReadText()
    {
        using Stream? stream = typeof(SettingsFile).Assembly
            .GetManifestResourceStream("Sy11a.Gate.sy11a-analyzers.schema.json");
        Assert.NotNull(stream);
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
