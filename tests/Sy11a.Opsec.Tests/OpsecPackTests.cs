using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Json.Schema;
using Sy11a.Git.Tests;
using Sy11a.Lint.Tests;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.Tests;

/// <summary>
/// The package of <c>sy11a-opsec</c> (case 0013 R-020): the shape file and its JSON Schema travel at the package root, the
/// packed shape file passes the packed schema, and it is the file the tool embeds.
/// </summary>
public sealed class OpsecPackTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Configuration { get; } = Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(static a => a.Key is "BuildConfiguration").Value!;

    // The text of the one root entry of that name.
    private static async Task<string> ReadRootEntryAsync(string package, string name)
    {
        await using ZipArchive archive = await ZipFile.OpenReadAsync(package, Token);
        ZipArchiveEntry entry = Assert.Single(archive.Entries, candidate => string.Equals(candidate.FullName, name, StringComparison.Ordinal));
        await using Stream stream = await entry.OpenAsync(Token);
        using StreamReader reader = new(stream);
        return await reader.ReadToEndAsync(Token);
    }

    private static bool Passes(string schema, string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return JsonSchema.FromText(schema).Evaluate(document.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List }).IsValid;
    }

    private static IEnumerable<(string Id, string Rule, string Kind, string Pattern, string Description)> Fields(OpsecRules rules)
        => rules.Shapes.Select(static shape => (shape.Id, shape.Rule, shape.Kind, shape.Pattern.ToString(), shape.Description));

    [Fact]
    public async Task The_nupkg_carries_the_shape_file_and_its_schema_at_its_root_and_the_file_passes_the_schemaAsync()
    {
        string output = Directory.CreateTempSubdirectory("sy11a-opsec-pack-").FullName;
        try
        {
            // The pack writes into its own folder with no build: the tool dll the CLI rows run stays as it is.
            string package = await ToolPackage.PackAsync(Path.Combine(RepositoryRoot.Find(), "src", "Sy11a.Opsec"), "Sy11a.Opsec", Configuration, output, Token);

            string rules = await ReadRootEntryAsync(package, "opsec-rules.json");
            string schema = await ReadRootEntryAsync(package, "opsec-rules.schema.json");

            Assert.True(Passes(schema, rules), "the packed shape file fails the packed schema");
            Assert.Equal(Fields(OpsecRules.Embedded), Fields(OpsecRules.Parse(rules)));
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }
}
