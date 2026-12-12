using System.Text.Json;
using Sy11a.Analyzers.Architecture;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Arch.Catalog;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The analyzer holds the shape names as constants (0005 step 4, Q3); these tests pin them to the catalog, and the five SYA02xx rules to
/// the shipped rule files.
/// </summary>
public sealed class ShapeNamesPinTests
{
    private static readonly string[] _shapeRuleIds = ["SYA0201", "SYA0202", "SYA0203", "SYA0204", "SYA0205"];

    private static readonly string[] _textFields = ["why", "do", "not"];

    private static string[] IdsOf(CatalogKind kind, bool withTemplateOnly)
    {
        CatalogLoadResult result = CatalogLoader.LoadEmbedded();
        Assert.Empty(result.Errors);
        return
        [
            .. result.Entries
                .Where(entry => entry.Kind == kind && (!withTemplateOnly || entry.Template is not null))
                .Select(entry => entry.Id)
                .Order(StringComparer.Ordinal),
        ];
    }

    private static JsonDocument ReadCatalogFile(string name)
        => JsonDocument.Parse(File.ReadAllText(Path.Combine(PackedTool.FindRepositoryRoot(), "catalog", name)));

    [Fact]
    public void TheShapeNames_AreThePatternEntriesThatHaveATemplate()
        => Assert.Equal<string>(IdsOf(CatalogKind.Pattern, withTemplateOnly: true), [.. ShapeNames.All.Order(StringComparer.Ordinal)], StringComparer.Ordinal);

    [Fact]
    public void TheRefactoringNames_AreTheRefactoringEntries()
        => Assert.Equal<string>(IdsOf(CatalogKind.Refactoring, withTemplateOnly: false), [.. ShapeNames.Refactorings.Order(StringComparer.Ordinal)], StringComparer.Ordinal);

    [Fact]
    public void NoShapeNameIsAlsoARefactoringName()
        => Assert.Empty(ShapeNames.All.Intersect(ShapeNames.Refactorings, StringComparer.Ordinal));

    [Fact]
    public void TheMarkerNames_AreTheTwoInterfacesOfTheShapes()
    {
        Assert.Equal("IAggregateRoot", ShapeMarkers.AggregateMarkerName);
        Assert.Equal("IValueObject", ShapeMarkers.ValueObjectMarkerName);
    }

    [Fact]
    public void TheRulesFile_ListsTheFiveShapeRules()
    {
        using JsonDocument rules = ReadCatalogFile("rules.json");

        string[] ids = [.. rules.RootElement.GetProperty("rules").EnumerateArray().Select(rule => rule.GetProperty("id").GetString()!)];

        Assert.All(_shapeRuleIds, id => Assert.Contains(id, ids, StringComparer.Ordinal));
    }

    [Fact]
    public void TheRuleTextFile_HasWhyDoAndNotForTheFiveShapeRules()
    {
        using JsonDocument texts = ReadCatalogFile("rule-text.json");
        JsonElement rules = texts.RootElement.GetProperty("rules");

        Assert.All(_shapeRuleIds, id =>
        {
            Assert.True(rules.TryGetProperty(id, out JsonElement text), id + " has no rule-text.json entry");
            foreach (string field in _textFields)
            {
                Assert.False(string.IsNullOrWhiteSpace(text.GetProperty(field).GetString()), id + " has no '" + field + "' text");
            }
        });
    }
}
