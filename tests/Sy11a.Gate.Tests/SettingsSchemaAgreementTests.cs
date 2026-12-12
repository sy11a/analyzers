using System.Text.Json;
using Sy11a.Gate.Settings;

namespace Sy11a.Gate.Tests;

// The embedded JSON Schema is the editor contract of the envelope and the loader is the gate's: they must agree.
public sealed class SettingsSchemaAgreementTests
{
    // These tests load through a test-only "docs" section, while the shipped schema describes the real, closed one. The
    // envelope fixtures therefore keep the content of "docs" to what both accept ({}); the real section is paired with
    // the schema in Sy11a.Docs.SmallTests (DocsSchemaAgreementTests). The "git" section is closed in the schema as well,
    // so its fixtures stay {} too; the real one is paired in Sy11a.Git.SmallTests (GitSchemaAgreementTests). The same holds for
    // "opsec": the real section is paired in Sy11a.Opsec.SmallTests (OpsecSchemaAgreementTests).
    [Theory]
    [InlineData("""{"schemaVersion": 1}""")]
    [InlineData("""{"$schema": "https://x/y.json", "schemaVersion": 1}""")]
    [InlineData("""{"schemaVersion": 1, "docs": {}}""")]
    [InlineData("""{"schemaVersion": 1, "git": {}}""")]
    [InlineData("""{"schemaVersion": 1, "docs": {}, "git": {}}""")]
    [InlineData("""{"schemaVersion": 1, "opsec": {}}""")]
    public void AValidEnvelope_PassesBothTheSchemaAndTheLoader(string json)
    {
        Assert.True(EmbeddedSchema.Passes(json), "the schema rejects it");
        Assert.False(SettingsTestKit.Load(json).IsError, "the loader rejects it");
    }

    [Theory]
    [InlineData("""{"schemaVersion": 1, "lint": {}}""")]
    [InlineData("""{"schemaVersion": 1, "zzz": 1}""")]
    [InlineData("""{"docs": {}}""")]
    [InlineData("{}")]
    [InlineData("""{"schemaVersion": 2}""")]
    [InlineData("""{"schemaVersion": "1"}""")]
    [InlineData("""{"schemaVersion": 1.5}""")]
    [InlineData("""{"schemaVersion": 1, "docs": 5}""")]
    [InlineData("""{"schemaVersion": 1, "docs": []}""")]
    [InlineData("""{"schemaVersion": 1, "git": "x"}""")]
    [InlineData("""{"schemaVersion": 1, "opsec": "x"}""")]
    [InlineData("""{"schemaVersion": 1, "opsec": []}""")]
    [InlineData("""{"schemaVersion": 1, "$schema": 5}""")]
    [InlineData("[]")]
    public void AnInvalidEnvelope_FailsBothTheSchemaAndTheLoader(string json)
    {
        Assert.False(EmbeddedSchema.Passes(json), "the schema accepts it");
        Assert.True(SettingsTestKit.Load(json).IsError, "the loader accepts it");
    }

    // The loader is deliberately stricter than the schema: JSON Schema reads 1.0 as the integer 1, the loader refuses it.
    [Fact]
    public void ASchemaVersionOfOnePointZero_PassesTheSchemaButFailsTheLoader()
    {
        const string json = """{"schemaVersion": 1.0}""";

        Assert.True(EmbeddedSchema.Passes(json));
        Assert.True(SettingsTestKit.Load(json).IsError);
    }

    [Fact]
    public void EveryKnownSection_IsInTheSchema()
    {
        using JsonDocument schema = JsonDocument.Parse(EmbeddedSchema.Text);
        JsonElement properties = schema.RootElement.GetProperty("properties");

        foreach (string section in SettingsFile.KnownSections)
        {
            Assert.True(properties.TryGetProperty(section, out _), "the schema lacks the section " + section);
        }
    }
}
