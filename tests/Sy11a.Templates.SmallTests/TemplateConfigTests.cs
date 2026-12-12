using System.Globalization;
using System.Text.Json;

namespace Sy11a.Templates.SmallTests;

/// <summary>
/// Every <c>.template.config/template.json</c> under <c>content/</c> (0005 R-041): it parses, its short name is its directory and one of
/// R-041's five, its identity is in the <c>Sy11a.Templates.</c> family, it is a C# item template, its namespace placeholder is bound, and
/// its <c>sourceName</c> renames the template's own types without touching the marker interfaces.
/// </summary>
public sealed class TemplateConfigTests
{
    private static readonly string[] _markers = ["IValueObject", "IAggregateRoot"];

    public static TheoryData<string> Templates { get; } = [.. TemplateTree.Names];

    public static TheoryData<string> RenamedTemplates { get; } = [.. TemplateTree.Names.Where(name => name is not "sy11a-module")];

    [Fact]
    public void TheContentDirectoriesAreRFortyOnesFiveTemplates()
        => Assert.Equal<string>(TemplateTree.Names, TemplateTree.TemplateDirectoryNames(), StringComparer.Ordinal);

    // Each row: a template, a slash-separated path into its template.json, and the string expected there. `<template>` stands for the template's own name.
    private static readonly (string Path, string Expected)[] _expectedValues =
    [
        ("shortName", "<template>"),
        ("tags/type", "item"),
        ("tags/language", "C#"),
        ("symbols/rootNamespace/type", "bind"),
        ("symbols/rootNamespace/binding", "msbuild:RootNamespace"),
        ("symbols/projectDirectory/binding", "msbuild:MSBuildProjectDirectory"),
        ("symbols/workingDirectory/binding", "env:PWD"),
        ("symbols/folderNamespace/type", "generated"),
        ("symbols/namespace/type", "parameter"),
        ("symbols/effectiveNamespace/type", "generated"),
        ("symbols/effectiveNamespace/generator", "coalesce"),
        ("symbols/effectiveNamespace/replaces", TemplateTree.Namespace),
        ("symbols/effectiveNamespace/parameters/sourceVariableName", "namespace"),
        ("symbols/effectiveNamespace/parameters/fallbackVariableName", "folderNamespace"),
        ("constraints/restored-csharp-project/type", "project-capability"),
        ("constraints/restored-csharp-project/args", "CSharp"),
    ];

    // The symbols that make the namespace: RootNamespace plus the folder relative to the project, overridden by --namespace.
    private static readonly string[] _namespaceChain =
        ["rootNamespace", "projectDirectory", "workingDirectory", "directoryPair", "relativeFolder", "namespacePair", "folderNamespace", "namespace", "effectiveNamespace"];

    public static TheoryData<string, string, string> ExpectedValues { get; } = BuildExpectedValues();

    private static TheoryData<string, string, string> BuildExpectedValues()
    {
        TheoryData<string, string, string> rows = [];
        foreach (string template in TemplateTree.Names)
        {
            foreach ((string path, string expected) in _expectedValues)
            {
                rows.Add(template, path, expected.Replace("<template>", template, StringComparison.Ordinal));
            }
        }

        return rows;
    }

    // The short name is the directory name, it is a C# item template, its namespace placeholder is replaced by effectiveNamespace (the
    // --namespace option when given, else the folder namespace), and it is constrained to a restored C# project.
    [Theory]
    [MemberData(nameof(ExpectedValues))]
    public void TheConfigHoldsTheExpectedValue(string template, string path, string expected)
        => Assert.Equal(expected, TemplateTree.ConfigValue(template, path.Split('/')));

    // The bare RootNamespace does not replace the placeholder: only effectiveNamespace does (issue #453).
    [Theory]
    [MemberData(nameof(Templates))]
    public void TheRootNamespaceBindingReplacesNothing(string template)
        => Assert.Null(TemplateTree.ConfigElement(template, "symbols", "rootNamespace", "replaces"));

    // Exactly one symbol replaces the placeholder (issue #453): with two, the result would depend on the order dotnet new applies them in.
    [Theory]
    [MemberData(nameof(Templates))]
    public void ExactlyOneSymbolReplacesTheNamespacePlaceholder(string template)
    {
        JsonElement symbols = TemplateTree.RequiredConfigElement(template, "symbols");

        string[] replacing =
        [
            .. symbols.EnumerateObject()
                .Where(symbol => symbol.Value.TryGetProperty("replaces", out JsonElement replaces) && replaces.GetString() == TemplateTree.Namespace)
                .Select(symbol => symbol.Name),
        ];
        Assert.Equal(["effectiveNamespace"], replacing);
    }

    // The five templates compute the namespace the same way and carry the same constraints, symbol by symbol.
    [Theory]
    [MemberData(nameof(Templates))]
    public void TheNamespaceChainAndTheConstraintsAreTheSameInEveryTemplate(string template)
    {
        const string reference = "sy11a-command";
        string[][] paths = [.. _namespaceChain.Select(symbol => new[] { "symbols", symbol }), ["constraints"]];
        foreach (string[] path in paths)
        {
            JsonElement expected = TemplateTree.RequiredConfigElement(reference, path);
            JsonElement actual = TemplateTree.RequiredConfigElement(template, path);
            Assert.True(JsonElement.DeepEquals(expected, actual), template + ": " + string.Join('/', path) + " differs from " + reference);
        }
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void TheIdentityIsInTheSy11aTemplatesFamily(string template)
    {
        string? identity = TemplateTree.ConfigValue(template, "identity");

        Assert.NotNull(identity);
        Assert.StartsWith("Sy11a.Templates.", identity, StringComparison.Ordinal);
        Assert.True(identity.Length > "Sy11a.Templates.".Length, template + ": the identity has nothing after the family prefix");
    }

    [Fact]
    public void NoTwoTemplatesShareAnIdentity()
    {
        HashSet<string?> identities = [with(StringComparer.Ordinal)];

        Assert.All(TemplateTree.Names, template => Assert.True(identities.Add(TemplateTree.ConfigValue(template, "identity")), template + " repeats an identity"));
    }

    // Each row: a template and the name it gives its output without -n (issue #466). preferDefaultName makes dotnet new take
    // defaultName instead of the current folder's name.
    public static TheoryData<string, string> DefaultNames { get; } = new()
    {
        { "sy11a-aggregate", "Aggregate" },
        { "sy11a-command", "Command" },
        { "sy11a-query", "Query" },
        { "sy11a-value-object", "ValueObject" },
    };

    [Fact]
    public void EveryTemplateButTheModuleHasADefaultName()
        => Assert.Equal<string>(TemplateTree.Names.Where(name => name is not "sy11a-module"), DefaultNames.Select(row => row.Data.Item1), StringComparer.Ordinal);

    [Theory]
    [MemberData(nameof(DefaultNames))]
    public void WithoutAName_TheTemplatePrefersItsDefaultName(string template, string defaultName)
    {
        Assert.Equal(defaultName, TemplateTree.ConfigValue(template, "defaultName"));
        Assert.Equal(JsonValueKind.True, TemplateTree.RequiredConfigElement(template, "preferDefaultName").ValueKind);
    }

    // The module's default would be `Module`, a VB keyword that CA1716 flags; without -n it takes the folder's name instead.
    [Theory]
    [InlineData("defaultName")]
    [InlineData("preferDefaultName")]
    public void TheModuleTemplateHasNoDefaultName(string key)
        => Assert.Null(TemplateTree.ConfigElement("sy11a-module", key));

    [Fact]
    public void TheModuleTemplateHasNoSourceName()
        => Assert.Null(TemplateTree.ConfigValue("sy11a-module", "sourceName"));

    [Theory]
    [MemberData(nameof(RenamedTemplates))]
    public void TheSourceNameNamesAtLeastOneSourceFile(string template)
    {
        string sourceName = SourceNameOf(template);

        Assert.Contains(TemplateTree.SourceFiles(template), file => Path.GetFileName(file).Contains(sourceName, StringComparison.Ordinal));
    }

    // The substring collision: `-n` replaces every occurrence of `sourceName`, so a sourceName inside a marker name (`ValueObject` in
    // `IValueObject`) would rename the marker too.
    [Theory]
    [MemberData(nameof(RenamedTemplates))]
    public void TheSourceNameNeverOccursInsideAMarkerName(string template)
    {
        string sourceName = SourceNameOf(template);

        Assert.All(_markers, marker => Assert.DoesNotContain(sourceName, marker, StringComparison.Ordinal));
    }

    // Every occurrence of `sourceName` in the template's sources starts an identifier, so `-n` renames only the template's own types.
    [Theory]
    [MemberData(nameof(RenamedTemplates))]
    public void EveryOccurrenceOfTheSourceNameStartsAnIdentifier(string template)
    {
        string sourceName = SourceNameOf(template);

        foreach (string file in TemplateTree.SourceFiles(template))
        {
            string text = File.ReadAllText(file);
            for (int index = text.IndexOf(sourceName, StringComparison.Ordinal); index >= 0; index = text.IndexOf(sourceName, index + 1, StringComparison.Ordinal))
            {
                Assert.False(index > 0 && IsIdentifierCharacter(text[index - 1]), Path.GetFileName(file) + ": " + sourceName + " occurs inside an identifier at offset " + index.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    private static bool IsIdentifierCharacter(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static string SourceNameOf(string template)
    {
        string? sourceName = TemplateTree.ConfigValue(template, "sourceName");
        Assert.False(string.IsNullOrEmpty(sourceName), template + " has no sourceName");
        return sourceName;
    }
}
