using System.Text.Json;
using Sy11a.Catalog.Cli;
using Sy11a.Catalog.Model;

namespace Sy11a.Catalog.SmallTests;

public sealed class RuleTextTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private string WriteTexts(string content) => _dir.WriteFile("rule-text.json", content);

    private static RuleEntry Rule(string id, string severity = "error")
        => new(id, "Pkg", "Title " + id, "Cat", "Description", HelpUri: null, "warning", EnabledByDefault: true, HasCodeFix: false, FixAll: false, new Decision(severity, Reason: null));

    [Fact]
    public void LoadRuleTexts_MissingFile_IsEmptyWithoutError()
    {
        IReadOnlyDictionary<string, RuleText> texts = GenerateCommand.LoadRuleTexts(_dir.Combine("absent.json"), out string? error);

        Assert.Null(error);
        Assert.Empty(texts);
    }

    [Fact]
    public void LoadRuleTexts_ValidFile_ReturnsEntries()
    {
        string path = WriteTexts(/*lang=json,strict*/ """
            {"schemaVersion":1,"rules":{
              "CA1000":{"why":"W1","do":"D1","not":"N1"},
              "MA0001":{"why":"W2","do":"D2\nline","not":"N2"}}}
            """);

        IReadOnlyDictionary<string, RuleText> texts = GenerateCommand.LoadRuleTexts(path, out string? error);

        Assert.Null(error);
        Assert.Equal(2, texts.Count);
        Assert.Equal(new RuleText("W1", "D1", "N1"), texts["CA1000"]);
        Assert.Equal(new RuleText("W2", "D2\nline", "N2"), texts["MA0001"]);
    }

    [Theory]
    [InlineData("not json {", "not valid JSON")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"rules":{}}""", "schemaVersion")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":1}""", "rules")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":1,"rules":{"CA1000":{"why":"","do":"d","not":"n"}}}""", "CA1000")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":1,"rules":{"CA1000":{"why":"w","do":" ","not":"n"}}}""", "CA1000")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":1,"rules":{"CA1000":{"why":"w","do":"d"}}}""", "CA1000")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":1,"rules":{"CA1000":{"why":"a","do":"d","not":"n"},"CA1000":{"why":"b","do":"d","not":"n"}}}""", "not valid JSON")]
    public void LoadRuleTexts_Invalid_IsError(string content, string expected)
    {
        IReadOnlyDictionary<string, RuleText> texts = GenerateCommand.LoadRuleTexts(WriteTexts(content), out string? error);

        Assert.NotNull(error);
        Assert.Contains(expected, error, StringComparison.Ordinal);
        Assert.Empty(texts);
    }

    [Fact]
    public void ApplyRuleTexts_TextLandsOnTheRightRule()
    {
        RuleEntry[] rules = [Rule("CA1000"), Rule("CA1001"), Rule("CA1002")];
        Dictionary<string, RuleText> texts = new(StringComparer.Ordinal) { ["CA1001"] = new RuleText("W", "D", "N") };

        IReadOnlyList<RuleEntry> merged = GenerateCommand.ApplyRuleTexts(rules, texts, out string? error);

        Assert.Null(error);
        Assert.Equal(3, merged.Count);
        Assert.Null(merged[0].Text);
        Assert.Equal(new RuleText("W", "D", "N"), merged[1].Text);
        Assert.Null(merged[2].Text);
    }

    [Fact]
    public void ApplyRuleTexts_UnknownId_IsError()
    {
        Dictionary<string, RuleText> texts = new(StringComparer.Ordinal) { ["CA9999"] = new RuleText("W", "D", "N") };

        _ = GenerateCommand.ApplyRuleTexts([Rule("CA1000")], texts, out string? error);

        Assert.NotNull(error);
        Assert.Contains("CA9999", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ApplyRuleTexts_RuleWithDecisionNone_IsError()
    {
        Dictionary<string, RuleText> texts = new(StringComparer.Ordinal) { ["CA1000"] = new RuleText("W", "D", "N") };

        _ = GenerateCommand.ApplyRuleTexts([Rule("CA1000", "none")], texts, out string? error);

        Assert.NotNull(error);
        Assert.Contains("CA1000", error, StringComparison.Ordinal);
        Assert.Contains("none", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialization_OmitsTextWhenNullAndWritesItWhenSet()
    {
        JsonSerializerOptions options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
        };

        using JsonDocument without = JsonDocument.Parse(JsonSerializer.Serialize(Rule("CA1000"), options));
        using JsonDocument with = JsonDocument.Parse(JsonSerializer.Serialize(Rule("CA1000") with { Text = new RuleText("W", "D", "N") }, options));

        Assert.False(without.RootElement.TryGetProperty("text", out _));
        JsonElement text = with.RootElement.GetProperty("text");
        Assert.Equal("W", text.GetProperty("why").GetString());
        Assert.Equal("D", text.GetProperty("do").GetString());
        Assert.Equal("N", text.GetProperty("not").GetString());
    }
}
