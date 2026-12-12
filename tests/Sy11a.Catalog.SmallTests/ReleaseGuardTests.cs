using System.Text.Json;

namespace Sy11a.Catalog.SmallTests;

/// <summary>
/// Checks that must hold before a release. A failure here is not a defect in the code under test: it marks work that
/// is still open.
/// </summary>
public sealed class ReleaseGuardTests
{
    private const string Placeholder = "TODO-APPROVAL";

    private static string FindRuleTextFile() => Path.Combine(RepositoryRoot.Find(), "catalog", "rule-text.json");

    [Fact]
    public void RuleText_HasNoPlaceholderLeft()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(FindRuleTextFile()));
        JsonElement rules = document.RootElement.GetProperty("rules");

        string[] pending =
        [
            .. rules.EnumerateObject()
                .Where(rule => rule.Value.EnumerateObject()
                    .Any(field => field.Value.GetString()?.Contains(Placeholder, StringComparison.Ordinal) is true))
                .Select(rule => rule.Name)
                .Order(StringComparer.Ordinal),
        ];

        Assert.True(
            pending.Length is 0,
            $"The operator's wording for the SYT rules is still pending: catalog/rule-text.json entries {string.Join(", ", pending)} contain {Placeholder}. Do not release until they carry approved text.");
    }

    // #1347: a release bumps the version files through release-please but left the checked-in catalog on the old version.
    [Fact]
    public void Catalog_records_the_released_sy11a_analyzers_version()
    {
        string root = RepositoryRoot.Find();
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, ".release-please", "manifest.json")));
        string released = manifest.RootElement.GetProperty(".").GetString()!;
        using JsonDocument catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "catalog", "rules.json")));
        string recorded = Assert.Single(
            catalog.RootElement.GetProperty("sources").EnumerateArray(),
            source => source.GetProperty("package").GetString() is "Sy11a.Analyzers").GetProperty("version").GetString()!;

        Assert.True(
            string.Equals(recorded, released, StringComparison.Ordinal),
            $"catalog/rules.json records Sy11a.Analyzers {recorded}, but .release-please/manifest.json releases {released}. Regenerate the catalog: dotnet run --project src/Sy11a.Catalog -- generate");
    }
}
