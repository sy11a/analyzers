using System.Text.Json;
using Sy11a.Opsec.Cli;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// The <c>$defs/opsec</c> entry of the shipped schema is the editor contract of the <c>opsec</c> section (case 0013 R-030,
/// R-031) and <see cref="OpsecSettings.Load"/> is the gate's: every valid fixture passes both, every invalid one fails both.
/// </summary>
/// <remarks>
/// Deliberate difference: the schema's <c>minLength</c> cannot see that a reason of spaces is empty, the loader can, and one
/// test pins the difference.
/// </remarks>
public sealed class OpsecSchemaAgreementTests
{
    private static bool LoaderAccepts(string json)
        => OpsecSettings.Load(new OpsecSettingsTests.MemoryRepository(json)).Problem is null;

    private static void AssertBothAgree(string opsec, bool valid)
    {
        string json = OpsecSettingsTests.FileWith(opsec);

        Assert.True(EmbeddedSchema.Passes(json) == valid, valid ? "the schema rejects it" : "the schema accepts it");
        Assert.True(LoaderAccepts(json) == valid, valid ? "the gate rejects it" : "the gate accepts it");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"allowPaths":[]}""")]
    [InlineData("""{"allowPaths":[{"path":"fixtures/**","rules":["SYO0002"],"reason":"synthetic tokens"}]}""")]
    [InlineData("""{"allowPaths":[{"path":"docs/*.md","rules":["SYO0003","SYO0002"],"reason":"documentation ranges"}]}""")]
    [InlineData("""{"allowPaths":[{"reason":"r","rules":["SYO0003"],"path":"a.txt"},{"path":"b/**","rules":["SYO0002"],"reason":"s"}]}""")]
    public void A_valid_opsec_section_passes_both_the_schema_and_the_gate(string opsec)
        => AssertBothAgree(opsec, valid: true);

    [Theory]
    [InlineData("""{"allowpaths":[]}""")]
    [InlineData("""{"allowPaths":"fixtures/**"}""")]
    [InlineData("""{"allowPaths":["fixtures/**"]}""")]
    [InlineData("""{"allowPaths":[{"path":"a/**","rules":["SYO0001"],"reason":"r"}]}""")]
    [InlineData("""{"allowPaths":[{"path":"a/**","rules":["SYO0002","SYO0001"],"reason":"r"}]}""")]
    [InlineData("""{"allowPaths":[{"path":"a/**","rules":["SYO0009"],"reason":"r"}]}""")]
    [InlineData("""{"allowPaths":[{"path":"a/**","rules":[],"reason":"r"}]}""")]
    [InlineData("""{"allowPaths":[{"path":"a/**","rules":["SYO0002"],"reason":""}]}""")]
    [InlineData("""{"allowPaths":[{"path":"a/**","rules":["SYO0002"]}]}""")]
    [InlineData("""{"allowPaths":[{"path":"a/**","reason":"r"}]}""")]
    [InlineData("""{"allowPaths":[{"rules":["SYO0002"],"reason":"r"}]}""")]
    [InlineData("""{"allowPaths":[{"path":"a/**","rules":["SYO0002"],"reason":"r","extra":1}]}""")]
    [InlineData("""{"allowPaths":[{"path":"/a/**","rules":["SYO0002"],"reason":"r"}]}""")]
    [InlineData("""{"allowPaths":[{"path":"a/../b","rules":["SYO0002"],"reason":"r"}]}""")]
    [InlineData("""{"allowPaths":[{"path":"c:/a","rules":["SYO0002"],"reason":"r"}]}""")]
    [InlineData("""{"allowPaths":[{"path":"","rules":["SYO0002"],"reason":"r"}]}""")]
    [InlineData("""{"allowPaths":[{"path":5,"rules":["SYO0002"],"reason":"r"}]}""")]
    [InlineData("""{"allowPaths":[{"path":"a/**","rules":"SYO0002","reason":"r"}]}""")]
    [InlineData("""{"allowPaths":[{"path":"a/**","rules":["SYO0002"],"reason":3}]}""")]
    [InlineData("[]")]
    [InlineData("5")]
    public void An_invalid_opsec_section_fails_both_the_schema_and_the_gate(string opsec)
        => AssertBothAgree(opsec, valid: false);

    [Fact]
    public void A_reason_of_spaces_passes_the_schema_but_fails_the_gate()
    {
        string json = OpsecSettingsTests.FileWith("""{"allowPaths":[{"path":"a/**","rules":["SYO0002"],"reason":"   "}]}""");

        Assert.True(EmbeddedSchema.Passes(json));
        Assert.False(LoaderAccepts(json));
    }

    [Fact]
    public void The_schema_names_the_opsec_section_and_its_one_key()
    {
        using JsonDocument schema = JsonDocument.Parse(EmbeddedSchema.Text);
        JsonElement root = schema.RootElement;

        Assert.Equal("#/$defs/opsec", root.GetProperty("properties").GetProperty("opsec").GetProperty("$ref").GetString());
        JsonElement opsec = root.GetProperty("$defs").GetProperty("opsec");
        Assert.False(opsec.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["allowPaths"], opsec.GetProperty("properties").EnumerateObject().Select(static property => property.Name),
            StringComparer.Ordinal);
        JsonElement entry = opsec.GetProperty("properties").GetProperty("allowPaths").GetProperty("items");
        Assert.Equal(
            ["path", "reason", "rules"],
            entry.GetProperty("required").EnumerateArray().Select(static name => name.GetString()).Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
        Assert.Equal(
            ["SYO0002", "SYO0003"],
            entry.GetProperty("properties").GetProperty("rules").GetProperty("items").GetProperty("enum").EnumerateArray().Select(static id => id.GetString()),
            StringComparer.Ordinal);
    }
}
