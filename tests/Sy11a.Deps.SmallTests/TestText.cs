namespace Sy11a.Deps.SmallTests;

/// <summary>
/// Builds the multi-line texts of the project, props and solution fixtures with a known line number for every element.
/// </summary>
internal static class TestText
{
    /// <summary>
    /// The lines joined with a line feed, no trailing one: line 1 is the first argument.
    /// </summary>
    public static string Lines(params string[] lines) => string.Join('\n', lines);

    /// <summary>
    /// A project whose one <c>PropertyGroup</c> holds the given elements; the first element is on line 3.
    /// </summary>
    public static string Project(params string[] elements)
        => Lines(["<Project Sdk=\"Microsoft.NET.Sdk\">", "<PropertyGroup>", .. elements, "</PropertyGroup>", "</Project>"]);

    /// <summary>
    /// A project with a single <c>TargetFramework</c> element on line 3.
    /// </summary>
    public static string ProjectOf(string frameworks)
        => Project($"<TargetFramework>{frameworks}</TargetFramework>");
}
