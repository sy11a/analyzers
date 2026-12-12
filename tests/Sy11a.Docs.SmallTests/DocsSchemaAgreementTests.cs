using System.Text.Json;
using Json.Schema;
using Sy11a.Docs.Cli;
using Sy11a.Gate.Settings;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The <c>$defs/docs</c> entry of the shipped schema is the editor contract of the <c>docs</c> section and
/// <see cref="DocsSettings.Section"/> is the gate's: every valid fixture passes both, every invalid one fails both.
/// </summary>
public sealed class DocsSchemaAgreementTests
{
    private static readonly Lazy<JsonSchema> _schema = new(() => JsonSchema.FromText(ReadSchema()));

    private static readonly EvaluationOptions _listOutput = new() { OutputFormat = OutputFormat.List };

    // Paths the fixtures name: the loader wants the ones that must exist, the schema does not look.
    private static readonly string[] _existing = ["docs/reference", "a.md", "b.md"];

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"claudeMdForm": "any"}""")]
    [InlineData("""{"claudeMdForm": "symlink"}""")]
    [InlineData("""{"claudeMdForm": "pointer"}""")]
    [InlineData("""{"loadSetParity": "block"}""")]
    [InlineData("""{"backtickPaths": "advisory"}""")]
    [InlineData("""{"sessionBudgetBytes": {}}""")]
    [InlineData("""{"sessionBudgetBytes": {"claude": 49152}}""")]
    [InlineData("""{"sessionBudgetBytes": {"claude": 1024, "opencode": 65536}}""")]
    [InlineData("""{"fileLimits": {"skill": {"lines": 500}}}""")]
    [InlineData("""{"fileLimits": {"agentsMd": {"lines": 400, "bytes": 32768}}}""")]
    [InlineData("""{"fileLimits": {"unscopedRule": {"bytes": 1}, "agent": {"bytes": 32768}}}""")]
    [InlineData("""{"fileLimits": {"handoff": {"lines": 300, "bytes": 1}, "skill": {"bytes": 65536}}}""")]
    [InlineData("""{"knowledgeRoot": "docs/reference"}""")]
    [InlineData("""{"legacyHomes": []}""")]
    [InlineData("""{"legacyHomes": ["docs/old", "plans"]}""")]
    [InlineData("""{"duplication": {"minWords": 30}}""")]
    [InlineData("""{"duplication": {"minWords": 80, "templatedSiblings": [["a.md", "b.md"]]}}""")]
    [InlineData("""{"secrets": {"markerCap": 0}}""")]
    [InlineData("""{"secrets": {"markerCap": 10}}""")]
    public void AValidDocsSection_PassesBothTheSchemaAndTheDeclaration(string docs)
        => AssertBothAgree(docs, valid: true);

    [Theory]
    [InlineData("""{"sessionBudgetBytes": {"claude": 70000}}""")]
    [InlineData("""{"sessionBudgetBytes": {"claude": 1023}}""")]
    [InlineData("""{"sessionBudgetBytes": {"opencode": 65537}}""")]
    [InlineData("""{"sessionBudgetBytes": {"claude": "big"}}""")]
    [InlineData("""{"sessionBudgetBytes": {"claude": 2000.5}}""")]
    [InlineData("""{"sessionBudgetBytes": {"gemini": 2000}}""")]
    [InlineData("""{"sessionBudgetBytes.claude": 2000}""")]
    [InlineData("""{"fileLimits": {"skill": {"lines": 501}}}""")]
    [InlineData("""{"fileLimits": {"skill": {"lines": 0}}}""")]
    [InlineData("""{"fileLimits": {"unscopedRule": {"lines": 10}}}""")]
    [InlineData("""{"fileLimits": {"agent": {"lines": 10}}}""")]
    [InlineData("""{"fileLimits": {"nope": {"lines": 10}}}""")]
    [InlineData("""{"fileLimits": {"agentsMd": {"lines": 401}}}""")]
    [InlineData("""{"fileLimits": {"handoff": {"lines": 301}}}""")]
    [InlineData("""{"fileLimits": {"handoff": {"bytes": 32769}}}""")]
    [InlineData("""{"fileLimits": 5}""")]
    [InlineData("""{"claudeMdForm": "both"}""")]
    [InlineData("""{"claudeMdForm": "ANY"}""")]
    [InlineData("""{"loadSetParity": "off"}""")]
    [InlineData("""{"backtickPaths": true}""")]
    [InlineData("""{"knowledgeRoot": 5}""")]
    [InlineData("""{"legacyHomes": "docs/old"}""")]
    [InlineData("""{"legacyHomes": [1]}""")]
    [InlineData("""{"duplication": {"minWords": 29}}""")]
    [InlineData("""{"duplication": {"minWords": 81}}""")]
    [InlineData("""{"duplication": {"templatedSiblings": [["a.md"]]}}""")]
    [InlineData("""{"duplication": {"templatedSiblings": [["a.md", "b.md", "c.md"]]}}""")]
    [InlineData("""{"duplication": {"other": 1}}""")]
    [InlineData("""{"secrets": {"markerCap": 11}}""")]
    [InlineData("""{"secrets": {"markerCap": -1}}""")]
    [InlineData("""{"unknownKey": 1}""")]
    [InlineData("[]")]
    [InlineData("5")]
    public void AnInvalidDocsSection_FailsBothTheSchemaAndTheDeclaration(string docs)
        => AssertBothAgree(docs, valid: false);

    [Fact]
    public void EveryDeclaredKeyIsInTheSchemaWithTheSameKindRangeAndValues()
    {
        using JsonDocument schema = JsonDocument.Parse(ReadSchema());
        JsonElement docs = schema.RootElement.GetProperty("$defs").GetProperty("docs");

        foreach (SettingDeclaration declaration in DocsSettings.Section.Keys)
        {
            JsonElement node = docs;
            foreach (string segment in declaration.Key.Split('.'))
            {
                Assert.True(node.GetProperty("properties").TryGetProperty(segment, out node), "the schema lacks " + declaration.Key);
            }

            AssertSameShape(declaration, node);
        }
    }

    [Fact]
    public void EveryKeyOfTheSchemaIsDeclared()
    {
        using JsonDocument schema = JsonDocument.Parse(ReadSchema());
        JsonElement docs = schema.RootElement.GetProperty("$defs").GetProperty("docs");
        HashSet<string> declared = DocsSettings.Section.Keys.Select(k => k.Key).ToHashSet(StringComparer.Ordinal);

        List<string> inSchema = [];
        CollectLeaves(docs, prefix: string.Empty, inSchema);

        Assert.Equal(declared.Order(StringComparer.Ordinal), inSchema.Order(StringComparer.Ordinal));
    }

    private static void AssertSameShape(SettingDeclaration declaration, JsonElement node)
    {
        switch (declaration)
        {
            case IntSetting integer:
                {
                    Assert.Equal("integer", node.GetProperty("type").GetString());
                    Assert.Equal(integer.Min, node.GetProperty("minimum").GetInt32());
                    Assert.Equal(integer.Max, node.GetProperty("maximum").GetInt32());
                    break;
                }

            case ChoiceSetting choice:
                {
                    Assert.Equal("string", node.GetProperty("type").GetString());
                    Assert.Equal(choice.Values, node.GetProperty("enum").EnumerateArray().Select(v => v.GetString()), StringComparer.Ordinal);
                    break;
                }

            case PathSetting:
                {
                    Assert.Equal("string", node.GetProperty("type").GetString());
                    break;
                }

            case StringListSetting:
                {
                    Assert.Equal("array", node.GetProperty("type").GetString());
                    Assert.Equal("string", node.GetProperty("items").GetProperty("type").GetString());
                    break;
                }

            case PathPairListSetting:
                {
                    Assert.Equal("array", node.GetProperty("type").GetString());
                    Assert.Equal(2, node.GetProperty("items").GetProperty("minItems").GetInt32());
                    Assert.Equal(2, node.GetProperty("items").GetProperty("maxItems").GetInt32());
                    break;
                }

            default:
                {
                    Assert.Fail("the declaration " + declaration.Key + " has a kind this test does not know");
                    break;
                }
        }
    }

    private static void CollectLeaves(JsonElement node, string prefix, List<string> leaves)
    {
        if (!node.TryGetProperty("properties", out JsonElement properties) || node.GetProperty("type").GetString() is not "object")
        {
            leaves.Add(prefix);
            return;
        }

        foreach (JsonProperty property in properties.EnumerateObject())
        {
            CollectLeaves(property.Value, prefix.Length is 0 ? property.Name : prefix + "." + property.Name, leaves);
        }
    }

    private static void AssertBothAgree(string docs, bool valid)
    {
        string json = DocsSettingsKit.File(docs);

        Assert.True(PassesSchema(json) == valid, valid ? "the schema rejects it" : "the schema accepts it");
        Assert.True(DocsSettingsKit.Load(json, _existing).IsError != valid, valid ? "the declaration rejects it" : "the declaration accepts it");
    }

    private static string ReadSchema()
    {
        const string name = "Sy11a.Gate.sy11a-analyzers.schema.json";
        using Stream stream = typeof(SettingsFile).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException("The assembly holds no " + name);
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    private static bool PassesSchema(string json)
    {
        using JsonDocument instance = JsonDocument.Parse(json);
        EvaluationResults results = _schema.Value.Evaluate(instance.RootElement, _listOutput);
        return results.IsValid;
    }
}
