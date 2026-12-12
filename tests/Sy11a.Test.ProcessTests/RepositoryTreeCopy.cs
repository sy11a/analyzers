namespace Sy11a.Test.ProcessTests;

/// <summary>
/// #1369 S4-1b: the smallest copy of this checkout that a row can restore and build without touching the live tree's obj/
/// and bin/ (a sandboxed restore rewrites obj/ to name a run folder that is deleted with the run; a build with its own
/// package folders writes its own closure): the tracked files at the root (the solution, Directory.Build.*,
/// Directory.Packages.props, global.json), under src/ (the production projects and their sources), catalog/ and tools/ (files
/// src/ projects include), and the project and MSBuild files under tests/ (the graph read evaluates every test project for
/// its facts; their sources are not read). The copy has no obj/ or bin/ of its own. Shared by DesignTimeBuildTests and
/// LintPackageFoldersTests.
/// </summary>
internal static class RepositoryTreeCopy
{
    public static async Task<string> CreateAsync(string repositoryRoot, string destination)
    {
        string tracked = await Sy11a.Lint.Tests.Git.RunAsync(repositoryRoot, "ls-files", "-z");
        foreach (string file in tracked.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(file => IsInTheCopy(file)))
        {
            CopyFile(repositoryRoot, destination, file);
        }

        return destination;
    }

    /// <summary>
    /// Copies the file at <paramref name="relativePath"/> of <paramref name="repositoryRoot"/> to the same place under
    /// <paramref name="destination"/>.
    /// </summary>
    public static void CopyFile(string repositoryRoot, string destination, string relativePath)
    {
        string target = Path.Combine(destination, relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(Path.Combine(repositoryRoot, relativePath), target);
    }

    private static bool IsInTheCopy(string file)
    {
        return !file.Contains('/', StringComparison.Ordinal)
            || file.StartsWith("src/", StringComparison.Ordinal)
            || file.StartsWith("catalog/", StringComparison.Ordinal)
            || file.StartsWith("tools/", StringComparison.Ordinal)
            || (file.StartsWith("tests/", StringComparison.Ordinal) && (file.EndsWith(".csproj", StringComparison.Ordinal) || file.EndsWith(".props", StringComparison.Ordinal) || file.EndsWith(".targets", StringComparison.Ordinal)));
    }
}
