using System.Text.Json;
using Json.Schema;
using Sy11a.Gate.Settings;
using Sy11a.Git.Settings;

namespace Sy11a.Git.SmallTests.Settings;

/// <summary>
/// The <c>$defs/git</c> entry of the shipped schema is the editor contract of the <c>git</c> section and
/// <see cref="GitSettings.Section"/> is the gate's: every valid fixture passes both, every invalid one fails both.
/// </summary>
/// <remarks>
/// Deliberate difference: <c>gateSignals.catalog</c> must exist in the repository for the loader, while the schema only
/// checks that it is a well-formed repository path, so the loader sees a repository that holds <c>catalog.json</c>, and
/// one test pins the difference.
/// </remarks>
public sealed class GitSchemaAgreementTests
{
    private static readonly Lazy<JsonSchema> _schema = new(() => JsonSchema.FromText(ReadSchema()));

    private static readonly EvaluationOptions _listOutput = new() { OutputFormat = OutputFormat.List };

    private static readonly string[] _existing = ["catalog.json", "rule-kinds.json"];

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"dialect": "conventional"}""")]
    [InlineData("""{"dialect": "backlog"}""")]
    [InlineData("""{"squashOnly": true}""")]
    [InlineData("""{"squashOnly": false}""")]
    [InlineData("""{"splitCodeAndText": {"code": [], "text": []}}""")]
    [InlineData("""{"splitCodeAndText": {"code": ["src/**"], "text": ["docs/**", "*.md"]}}""")]
    [InlineData("""{"localOnlyFiles": []}""")]
    [InlineData("""{"localOnlyFiles": ["next-session.md"]}""")]
    [InlineData("""{"generatedDirs": []}""")]
    [InlineData("""{"generatedDirs": ["dist", ".angular", "coverage-report"]}""")]
    [InlineData("""{"releasePlease": true}""")]
    [InlineData("""{"releasePlease": false}""")]
    [InlineData("""{"gateSignals": {"catalog": "catalog.json", "globalconfig": []}}""")]
    [InlineData("""{"gateSignals": {"catalog": "catalog.json", "globalconfig": ["a.globalconfig", "b.globalconfig"]}}""")]
    [InlineData("""{"gateSignals": {"catalog": "catalog.json", "globalconfig": [], "ruleKinds": "rule-kinds.json"}}""")]
    [InlineData("""{"gateSignals": {"catalog": "catalog.json", "globalconfig": ["a.globalconfig"], "ruleKinds": "rule-kinds.json"}}""")]
    [InlineData("""{"largeBlobBytes": 262144}""")]
    [InlineData("""{"largeBlobBytes": 1048576}""")]
    [InlineData("""{"largeBlobBytes": 10485760}""")]
    [InlineData("""{"dialect": "backlog", "squashOnly": true, "splitCodeAndText": {"code": ["src/**"], "text": ["docs/**"]}, "localOnlyFiles": ["x.md"], "releasePlease": true, "gateSignals": {"catalog": "catalog.json", "globalconfig": ["g.globalconfig"]}, "largeBlobBytes": 2097152}""")]
    public void AValidGitSection_PassesBothTheSchemaAndTheDeclaration(string git)
        => AssertBothAgree(git, valid: true);

    [Theory]
    [InlineData("""{"unknownKey": 1}""")]
    [InlineData("""{"dialect": "other"}""")]
    [InlineData("""{"dialect": "Conventional"}""")]
    [InlineData("""{"dialect": 1}""")]
    [InlineData("""{"squashOnly": "yes"}""")]
    [InlineData("""{"squashOnly": 1}""")]
    [InlineData("""{"releasePlease": "auto"}""")]
    [InlineData("""{"releasePlease": null}""")]
    [InlineData("""{"localOnlyFiles": "x.md"}""")]
    [InlineData("""{"localOnlyFiles": [1]}""")]
    [InlineData("""{"generatedDirs": "dist"}""")]
    [InlineData("""{"generatedDirs": [1]}""")]
    [InlineData("""{"generatedDirs": [null]}""")]
    [InlineData("""{"largeBlobBytes": 262143}""")]
    [InlineData("""{"largeBlobBytes": 10485761}""")]
    [InlineData("""{"largeBlobBytes": 0}""")]
    [InlineData("""{"largeBlobBytes": -1}""")]
    [InlineData("""{"largeBlobBytes": "big"}""")]
    [InlineData("""{"largeBlobBytes": 300000.5}""")]
    [InlineData("""{"splitCodeAndText": {}}""")]
    [InlineData("""{"splitCodeAndText": {"code": []}}""")]
    [InlineData("""{"splitCodeAndText": {"text": []}}""")]
    [InlineData("""{"splitCodeAndText": {"code": [], "text": [], "other": []}}""")]
    [InlineData("""{"splitCodeAndText": {"code": "src/**", "text": []}}""")]
    [InlineData("""{"splitCodeAndText": {"code": [], "text": [1]}}""")]
    [InlineData("""{"splitCodeAndText": []}""")]
    [InlineData("""{"splitCodeAndText.code": []}""")]
    [InlineData("""{"gateSignals": {}}""")]
    [InlineData("""{"gateSignals": {"catalog": "catalog.json"}}""")]
    [InlineData("""{"gateSignals": {"globalconfig": []}}""")]
    [InlineData("""{"gateSignals": {"catalog": "catalog.json", "globalconfig": [], "other": 1}}""")]
    [InlineData("""{"gateSignals": {"catalog": 5, "globalconfig": []}}""")]
    [InlineData("""{"gateSignals": {"catalog": "catalog.json", "globalconfig": "g"}}""")]
    [InlineData("""{"gateSignals": "catalog.json"}""")]
    [InlineData("""{"gateSignals": {"catalog": "catalog.json", "globalconfig": [], "ruleKinds": 5}}""")]
    [InlineData("""{"gateSignals": {"catalog": "catalog.json", "globalconfig": [], "ruleKinds": null}}""")]
    [InlineData("""{"gateSignals": {"catalog": "catalog.json", "globalconfig": [], "ruleKinds": ["rule-kinds.json"]}}""")]
    [InlineData("""{"gateSignals": {"catalog": "catalog.json", "globalconfig": [], "ruleKinds": {"path": "rule-kinds.json"}}}""")]
    [InlineData("""{"gateSignals": {"ruleKinds": "rule-kinds.json"}}""")]
    [InlineData("""{"gateSignals": {"catalog": "catalog.json", "ruleKind": "rule-kinds.json", "globalconfig": []}}""")]
    [InlineData("[]")]
    [InlineData("5")]
    [InlineData("\"x\"")]
    public void AnInvalidGitSection_FailsBothTheSchemaAndTheDeclaration(string git)
        => AssertBothAgree(git, valid: false);

    // The deliberate difference: the schema cannot look at the repository, so a catalog that does not exist passes it.
    [Fact]
    public void AMissingCatalogFile_PassesTheSchemaButFailsTheDeclaration()
    {
        string json = File("""{"gateSignals": {"catalog": "missing.json", "globalconfig": []}}""");

        Assert.True(PassesSchema(json));
        Assert.True(Load(json).IsError);
    }

    // Same deliberate difference as the catalog: the schema cannot look at the repository.
    [Fact]
    public void AMissingRuleKindsFile_PassesTheSchemaButFailsTheDeclaration()
    {
        string json = File("""{"gateSignals": {"catalog": "catalog.json", "globalconfig": [], "ruleKinds": "missing.json"}}""");

        Assert.True(PassesSchema(json));
        Assert.True(Load(json).IsError);
    }

    // The names of generatedDirs: the schema's pattern and the git section's own check both refuse an entry that is no
    // directory name, while the shared declaration alone sees only a list of strings.
    [Theory]
    [InlineData("a/b")]
    [InlineData("")]
    [InlineData("..")]
    [InlineData(" dist")]
    [InlineData("*")]
    [InlineData("{dist,out}")]
    [InlineData("!dist")]
    public void AGeneratedDirsEntryThatIsNoDirectoryName_FailsTheSchemaAndTheGitSection(string entry)
    {
        string json = File($$"""{"generatedDirs": ["dist", "{{entry}}"]}""");

        Assert.False(PassesSchema(json));
        Assert.NotNull(GitSettings.Load(new MemoryRepository(json, _existing)).Problem);
    }

    [Fact]
    public void RuleKindsIsAPropertyOfGateSignalsButIsNotRequired()
    {
        using JsonDocument schema = JsonDocument.Parse(ReadSchema());
        JsonElement gateSignals = schema.RootElement.GetProperty("$defs").GetProperty("git").GetProperty("properties").GetProperty("gateSignals");

        string[] required = [.. gateSignals.GetProperty("required").EnumerateArray().Select(static name => name.GetString()!)];

        Assert.True(gateSignals.GetProperty("properties").TryGetProperty("ruleKinds", out _));
        Assert.DoesNotContain("ruleKinds", required, StringComparer.Ordinal);
        Assert.Equal(["catalog", "globalconfig"], [.. required.Order(StringComparer.Ordinal)]);
    }

    [Fact]
    public void EveryDeclaredKeyIsInTheSchemaWithTheSameKindRangeAndValues()
    {
        using JsonDocument schema = JsonDocument.Parse(ReadSchema());
        JsonElement git = schema.RootElement.GetProperty("$defs").GetProperty("git");

        foreach (SettingDeclaration declaration in GitSettings.Section.Keys)
        {
            JsonElement node = git;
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
        JsonElement git = schema.RootElement.GetProperty("$defs").GetProperty("git");
        List<string> inSchema = [];
        CollectLeaves(git, prefix: string.Empty, inSchema);

        Assert.Equal(
            GitSettings.Section.Keys.Select(k => k.Key).Order(StringComparer.Ordinal),
            inSchema.Order(StringComparer.Ordinal));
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

            case BoolSetting:
                {
                    Assert.Equal("boolean", node.GetProperty("type").GetString());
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

    private static string File(string git) => """{"schemaVersion": 1, "git": """ + git + "}";

    private static SettingsLoadResult Load(string json)
        => SettingsLoader.Load(new MemoryRepository(json, _existing), GitSettings.Section);

    private static void AssertBothAgree(string git, bool valid)
    {
        string json = File(git);

        Assert.True(PassesSchema(json) == valid, valid ? "the schema rejects it" : "the schema accepts it");
        Assert.True(Load(json).IsError != valid, valid ? "the declaration rejects it" : "the declaration accepts it");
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
        return _schema.Value.Evaluate(instance.RootElement, _listOutput).IsValid;
    }

    private sealed class MemoryRepository(string file, IEnumerable<string> paths) : ISettingsRepository
    {
        private readonly HashSet<string> _paths = new(paths, StringComparer.Ordinal);

        public string? ReadSettingsFile() => file;

        public bool Exists(string repositoryPath) => _paths.Contains(repositoryPath);
    }
}
