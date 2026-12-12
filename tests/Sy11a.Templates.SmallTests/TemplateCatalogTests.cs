namespace Sy11a.Templates.SmallTests;

/// <summary>
/// The templates and the catalog agree (0005 R-041, the step 3 exit criterion): the template directories are exactly R-041's five names
/// together with every <c>template:</c> a catalog entry in <c>catalog/patterns/*.yaml</c> names.
/// </summary>
public sealed class TemplateCatalogTests
{
    private const string TemplateKey = "template:";

    [Fact]
    public void TheCatalogNamesTheTwoShapeTemplates()
        => Assert.Equal<string>(["sy11a-aggregate", "sy11a-value-object"], CatalogTemplates(), StringComparer.Ordinal);

    [Fact]
    public void TheTemplateDirectoriesAreTheCatalogTemplatesAndRFortyOnesFive()
    {
        string[] expected = [.. TemplateTree.Names.Union(CatalogTemplates(), StringComparer.Ordinal).Order(StringComparer.Ordinal)];

        Assert.Equal<string>(expected, TemplateTree.TemplateDirectoryNames(), StringComparer.Ordinal);
    }

    // The `template:` lines of the catalog's entries, read as text: a top-level `template: <name>` line per entry that has one.
    private static string[] CatalogTemplates()
    {
        string patterns = Path.Combine(TemplateTree.RepositoryRoot, "catalog", "patterns");
        return
        [
            .. Directory.GetFiles(patterns, "*.yaml")
                .SelectMany(path => File.ReadLines(path))
                .Where(line => line.StartsWith(TemplateKey, StringComparison.Ordinal))
                .Select(line => line[TemplateKey.Length..].Trim())
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
    }
}
