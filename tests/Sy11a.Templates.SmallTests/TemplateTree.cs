using System.Text.Json;

namespace Sy11a.Templates.SmallTests;

/// <summary>
/// The template content tree in the repository: <c>src/Sy11a.Templates/content/&lt;template&gt;/</c>, found by walking up from the test
/// assembly to <c>Sy11a.Analyzers.slnx</c>. R-041's five names live here, once.
/// </summary>
internal static class TemplateTree
{
    // R-041's five template names.
    public static readonly string[] Names = ["sy11a-aggregate", "sy11a-command", "sy11a-module", "sy11a-query", "sy11a-value-object"];

    public const string Namespace = "Sy11aTemplateNamespace";

    public static string RepositoryRoot { get; } = Sy11a.Lint.Tests.RepositoryRoot.Find();

    public static string ContentDirectory => Path.Combine(RepositoryRoot, "src", "Sy11a.Templates", "content");

    public static string TemplateDirectory(string template) => Path.Combine(ContentDirectory, template);

    public static string[] TemplateDirectoryNames()
        => [.. Directory.GetDirectories(ContentDirectory).Select(directory => Path.GetFileName(directory)).OfType<string>().Order(StringComparer.Ordinal)];

    public static string[] SourceFiles(string template)
        => [.. Directory.GetFiles(TemplateDirectory(template), "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];

    // The string at `path` in the template's `.template.config/template.json`, or null when a step of the path is absent.
    public static string? ConfigValue(string template, params string[] path)
        => ConfigElement(template, path)?.GetString();

    // The JSON element at `path` in the template's `.template.config/template.json`, or null when a step of the path is absent.
    public static JsonElement? ConfigElement(string template, params string[] path)
    {
        using FileStream stream = File.OpenRead(Path.Combine(TemplateDirectory(template), ".template.config", "template.json"));
        using JsonDocument config = JsonDocument.Parse(stream);
        JsonElement element = config.RootElement;
        foreach (string name in path)
        {
            if (!element.TryGetProperty(name, out element))
            {
                return null;
            }
        }

        return element.Clone();
    }

    // The JSON element at `path`; fails the test when a step of the path is absent.
    public static JsonElement RequiredConfigElement(string template, params string[] path)
    {
        JsonElement? element = ConfigElement(template, path);
        Assert.True(element is not null, template + ": template.json has no " + string.Join('/', path));
        return element.Value;
    }

}
