namespace Sy11a.Gate;

// The Include patterns a project declares for an item list.
//
// MSBuild expands a wildcard in an item's Include at evaluation, so the item
// list of a project that declares `src/*/Cli/CliRoot.cs` holds the files the
// glob matched - and nothing else. A file that is not there (a file the
// change set deleted) is not among them, so the declaration of that file is
// invisible to everything that reads the evaluated items.
//
// The pattern survives in two places: the project file, and the property a
// project declares it in. These helpers read it in both shapes.
public static class ProjectItemPatterns
{
    // The property a project declares the patterns of its reads in. MSBuild
    // expands a property's value when the property is defined, so the value
    // holds the pattern with the project's own directory in it - and no glob
    // is expanded in it, the property is a plain string.
    public const string PatternsProperty = "Sy11aTestRepositoryReadPatterns";

    // The patterns of a ';'-separated list of Include patterns, each one
    // resolved against the project's own directory.
    public static IReadOnlyList<string> Split(string patterns, string projectPath)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        ArgumentNullException.ThrowIfNull(projectPath);

        List<string> resolved = [];
        foreach (string pattern in patterns.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string value = Resolve(pattern, projectPath);
            if (value.Length is not 0)
            {
                resolved.Add(value);
            }
        }

        return resolved;
    }

    // The pattern with the properties a declaration uses resolved: the
    // project's own directory. A pattern that names another property is left
    // as it is - the file system cannot resolve it either.
    public static string Resolve(string pattern, string projectPath)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(projectPath);

        string directory = ProjectDirectory(projectPath);
        string resolved = pattern
            .Replace("$(MSBuildThisFileDirectory)", directory, StringComparison.Ordinal)
            .Replace("$(MSBuildProjectDirectory)", directory, StringComparison.Ordinal);
        return resolved.Trim();
    }

    // The project's own directory, with the trailing separator the property
    // `$(MSBuildThisFileDirectory)` carries: a declaration spells its paths
    // against it.
    private static string ProjectDirectory(string projectPath)
    {
        string directory = Path.GetDirectoryName(projectPath) ?? string.Empty;
        return directory.Length is 0 || directory.EndsWith(Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? directory
            : directory + Path.DirectorySeparatorChar;
    }
}
