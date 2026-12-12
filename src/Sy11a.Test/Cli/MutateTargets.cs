using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Cli;

// The production-project / changed-file mapping the mutate flows
// share (R-090, R-091): the facts-by-path map, the production project
// set and directory map, and the group-changed-files-by-deepest-
// production-project step. It lives apart from `MutateCommand`, which
// is over the SYA0103 coupling limit when the mapping lives in it
// (0003 R-050).
internal static class MutateTargets
{
    // Maps every fact to its normalized project path so the iteration
    // can look production projects up in O(1). The normalized form
    // is the full path with forward slashes
    // (`PathHelper.NormalizeAbsolute`); the graph's
    // `DirectReferences` returns the same shape, so the two views
    // line up.
    internal static Dictionary<string, TestProjectFacts> BuildFactsByPath(IReadOnlyList<TestProjectFacts> facts)
        => TestProjectKind.ByNormalizedPath(facts);

    internal static IReadOnlySet<string> ProductionProjectsOf(IReadOnlyDictionary<string, TestProjectFacts> factsByPath)
    {
        HashSet<string> set = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, TestProjectFacts> entry in factsByPath)
        {
            if (TestProjectKind.IsProduction(entry.Value))
            {
                _ = set.Add(entry.Key);
            }
        }
        return set;
    }

    internal static Dictionary<string, string> ProductionProjectDirectories(
        IReadOnlyDictionary<string, TestProjectFacts> factsByPath,
        string repositoryRoot)
    {
        Dictionary<string, string> directories = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, TestProjectFacts> entry in factsByPath)
        {
            if (!TestProjectKind.IsProduction(entry.Value))
            {
                continue;
            }

            string relative = PathHelper.ToRepoRelative(entry.Key, repositoryRoot);
            directories[entry.Key] = TestChangeAnalyzer.GetProjectDirectory(relative);
        }
        return directories;
    }

    // The MSBuild-evaluated language version of a production project (the
    // `langVersion` fact of its evaluation), or empty when the project has
    // no facts entry. The pair flow carries it into the Stryker config
    // (#1541): the mutation build compiles the production sources in-process
    // with Stryker's own Roslyn and takes its dialect from the config's
    // `language-version`, not from MSBuild, so this fact is the only way the
    // production project's language version reaches the mutant build.
    internal static string ResolveLangVersion(
        string productionProjectPath,
        IReadOnlyDictionary<string, TestProjectFacts> factsByPath)
    {
        return factsByPath.TryGetValue(PathHelper.NormalizeAbsolute(productionProjectPath), out TestProjectFacts? fact)
            ? fact.LangVersion
            : string.Empty;
    }

    // Every changed `.cs` file, keyed by its repository-relative path.
    // The value is the empty list: the group-by-deepest-directory step
    // (R-091) only needs the key set; the file's changed-line ranges
    // are read from `changedLines.Files` directly when the patterns
    // are built.
    private static IReadOnlyDictionary<string, IReadOnlyList<string>> ChangedSourceFilesByPath(ChangedLines changedLines)
    {
        Dictionary<string, IReadOnlyList<string>> files = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, ChangedFileLines> entry in changedLines.Files)
        {
            string filePath = entry.Key;
            if (!filePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            files[filePath] = [];
        }

        return files;
    }

    // Groups every changed .cs file by its deepest owning production
    // project directory (R-091): a file `src/A/B.cs` whose deepest
    // production project is `src/A/` is run against that project
    // alone, never against `src/` or the repository root. A file not
    // under any production project is dropped.
    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> GroupChangedFilesByDeepestProductionProject(
        ChangedLines changedLines,
        Dictionary<string, string> productionDirectories)
    {
        IReadOnlyDictionary<string, IReadOnlyList<string>> changedFilesByPath = ChangedSourceFilesByPath(changedLines);
        IReadOnlyList<string> productionDirectoryList = [.. productionDirectories.Values];
        return MutationPaths.GroupChangedFilesByDeepestDirectory(changedFilesByPath, productionDirectoryList);
    }
}
