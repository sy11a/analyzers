using System.Text.Json;
using Json.Schema;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Arch.Catalog;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// The JSON Schema is the editor contract and the typed model is the analyzer's: they must agree. Every valid fixture passes
/// both; every invalid fixture whose problem the schema can express fails both (<c>invalid-both</c>); the cross-reference
/// problems a schema cannot express fail only the parser (<c>invalid-parser-only</c>, and the schema accepts them).
/// </summary>
public sealed class SchemaAgreementTests
{
    private static readonly JsonSchema _schema = JsonSchema.FromText(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "assets", "architecture.schema.json")));

    public static IEnumerable<TheoryDataRow<string>> Valid() => Fixtures("valid");

    public static IEnumerable<TheoryDataRow<string>> InvalidBoth() => Fixtures("invalid-both");

    public static IEnumerable<TheoryDataRow<string>> InvalidParserOnly() => Fixtures("invalid-parser-only");

    private static IEnumerable<TheoryDataRow<string>> Fixtures(string folder)
    {
        string[] files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "fixtures", "manifests", folder), "*.yaml");
        Assert.NotEmpty(files);
        return files
            .Order(StringComparer.Ordinal)
            .Select(f => Path.Combine(folder, Path.GetFileName(f)))
            .Select(relative => new TheoryDataRow<string>(relative) { TestDisplayName = relative });
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "manifests", relative));

    private static bool PassesSchema(string yaml)
    {
        JsonElement json = JsonSerializer.SerializeToElement(CatalogYamlJson.Parse(yaml));
        return _schema.Evaluate(json, new EvaluationOptions { OutputFormat = OutputFormat.List }).IsValid;
    }

    private static bool PassesParser(string relative, string yaml)
        => ManifestParser.Parse(relative, SourceText.From(yaml)).Success;

    [Theory]
    [MemberData(nameof(Valid))]
    public void AValidFixture_PassesBothTheSchemaAndTheParser(string relative)
    {
        string yaml = Read(relative);

        Assert.True(PassesSchema(yaml), "the schema rejects it");
        Assert.True(PassesParser(relative, yaml), "the parser rejects it");
    }

    [Theory]
    [MemberData(nameof(InvalidBoth))]
    public void AnInvalidFixture_FailsBothTheSchemaAndTheParser(string relative)
    {
        string yaml = Read(relative);

        Assert.False(PassesSchema(yaml), "the schema accepts it");
        Assert.False(PassesParser(relative, yaml), "the parser accepts it");
    }

    [Theory]
    [MemberData(nameof(InvalidParserOnly))]
    public void ACrossReferenceProblem_FailsOnlyTheParser(string relative)
    {
        string yaml = Read(relative);

        Assert.True(PassesSchema(yaml), "the schema should not be able to express it, yet it rejects it");
        Assert.False(PassesParser(relative, yaml), "the parser accepts it");
    }
}
