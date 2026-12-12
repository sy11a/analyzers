using System.Text.Json;

namespace Sy11a.Templates.SmallTests;

/// <summary>
/// The <c>sy11a-module</c> config: a required <c>--shape</c> choice picks one marker and the first type of that shape, the type taken
/// from the sibling shape template through a <c>../</c> source whose condition names the same choice, and renamed by <c>-n</c> the
/// way the sibling's own <c>sourceName</c> renames it.
/// </summary>
public sealed class ModuleTemplateConfigTests
{
    private const string Module = "sy11a-module";

    // Each row: a shape choice, the sibling template that holds its first type, and the marker the module keeps for it.
    public static TheoryData<string, string, string> Shapes { get; } = new()
    {
        { "value-object", "sy11a-value-object", "IValueObject.cs" },
        { "aggregate", "sy11a-aggregate", "IAggregateRoot.cs" },
    };

    // Each row: a shape choice and the marker the module keeps for it.
    public static TheoryData<string, string> Markers { get; } = new()
    {
        { "value-object", "IValueObject.cs" },
        { "aggregate", "IAggregateRoot.cs" },
    };

    // The two sibling shape templates whose first type the module emits.
    public static TheoryData<string> Siblings { get; } = ["sy11a-value-object", "sy11a-aggregate"];

    [Fact]
    public void TheShapeIsARequiredChoiceOfExactlyTheTwoShapes()
    {
        JsonElement shape = TemplateTree.RequiredConfigElement(Module, "symbols", "shape");

        Assert.Equal("parameter", shape.GetProperty("type").GetString());
        Assert.Equal("choice", shape.GetProperty("datatype").GetString());
        Assert.True(shape.GetProperty("isRequired").GetBoolean());
        string?[] choices = [.. shape.GetProperty("choices").EnumerateArray().Select(choice => choice.GetProperty("choice").GetString())];
        Assert.Equal(["value-object", "aggregate"], choices);
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void TheSiblingSourceOfTheShapeHasTheShapesCondition(string shape, string sibling, string marker)
    {
        JsonElement source = Assert.Single(Sources(), s => s.GetProperty("source").GetString() == "../" + sibling + "/");

        Assert.Equal("./", source.GetProperty("target").GetString());
        Assert.Equal(Condition("==", shape), source.GetProperty("condition").GetString());
        Assert.Contains(".template.config/**", source.GetProperty("exclude").EnumerateArray().Select(e => e.GetString()), StringComparer.Ordinal);
        Assert.True(Directory.Exists(TemplateTree.TemplateDirectory(sibling)), sibling + " is not a template directory");
        Assert.DoesNotContain(TemplateTree.SourceFiles(sibling), file => Path.GetFileName(file) == marker);
    }

    // The module's own files are the markers; the one of the other shape is excluded under the negated condition.
    [Theory]
    [MemberData(nameof(Markers))]
    public void TheOwnSourceExcludesTheMarkerOfTheOtherShape(string shape, string marker)
    {
        JsonElement own = Assert.Single(Sources(), s => s.GetProperty("source").GetString() is "./");

        JsonElement modifier = Assert.Single(own.GetProperty("modifiers").EnumerateArray(), m => m.GetProperty("condition").GetString() == Condition("!=", shape));
        string?[] excluded = [.. modifier.GetProperty("exclude").EnumerateArray().Select(e => e.GetString())];
        Assert.Equal<string?>([marker], excluded, StringComparer.Ordinal);
        Assert.Contains(TemplateTree.SourceFiles(Module), file => Path.GetFileName(file) == marker);
    }

    // -n reaches the sibling's files through a derived symbol that replaces (and renames files by) the sibling's sourceName.
    [Theory]
    [MemberData(nameof(Siblings))]
    public void ANameSymbolReplacesTheSiblingsSourceName(string sibling)
    {
        string? sourceName = TemplateTree.ConfigValue(sibling, "sourceName");
        Assert.False(string.IsNullOrEmpty(sourceName), sibling + " has no sourceName");

        JsonElement symbol = Assert.Single(
            TemplateTree.RequiredConfigElement(Module, "symbols").EnumerateObject().Select(p => p.Value),
            s => s.TryGetProperty("replaces", out JsonElement replaces) && replaces.GetString() == sourceName);
        Assert.Equal("derived", symbol.GetProperty("type").GetString());
        Assert.Equal("name", symbol.GetProperty("valueSource").GetString());
        Assert.Equal(sourceName, symbol.GetProperty("fileRename").GetString());
    }

    private static JsonElement[] Sources() => [.. TemplateTree.RequiredConfigElement(Module, "sources").EnumerateArray()];

    private static string Condition(string comparison, string shape) => "(shape " + comparison + " \"" + shape + "\")";
}
