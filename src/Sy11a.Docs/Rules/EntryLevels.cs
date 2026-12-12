using Sy11a.Docs.Repository;

namespace Sy11a.Docs.Rules;

// The levels of the entry files: the directories that hold a tracked
// `CLAUDE.md` or `AGENTS.md`, the levels of the chain of Codex, and the
// `CLAUDE.md` of a `.claude/` directory that is an entry file of its own.
internal static class EntryLevels
{
    // The levels of the entry files: the directories that hold a tracked
    // `CLAUDE.md` or `AGENTS.md`, in the ordinal order of the directory,
    // so the report of a run does not depend on the order of the index.
    //
    // The levels come from the inventory of the AI items (R-035). A file
    // under a `.claude` directory is no entry file of a level here: Claude
    // Code reads `.claude/CLAUDE.md` as the project file of the directory
    // above it, and `ClaudeProjectFiles` gives those files apart, as
    // entries of their own. SYD0001 maps the project file to the level of
    // the directory above it for its pair form (issue #736); the rules
    // that read these levels keep the file an entry of its own.
    public static IReadOnlyList<string> Directories(IReadOnlyDictionary<string, AiCollection> inventory)
        => LevelsOf(inventory, static path => !RepositoryPaths.HasSegment(path, ".claude"));

    // The levels of the chain of Codex: the directories that hold a
    // tracked `AGENTS.md`, in the ordinal order of the directory.
    //
    // The `.claude` exclusion of the levels of the entry files does not
    // hold here: Codex knows no `.claude` directory.
    public static IReadOnlyList<string> AgentsDirectories(IReadOnlyDictionary<string, AiCollection> inventory)
        => LevelsOf(inventory, static path => RepositoryPaths.FileName(path) is EntryFiles.AgentsMd);

    // The directories of the levels: the directory of every tracked entry
    // file the filter holds, in the ordinal order of the directory.
    private static IReadOnlyList<string> LevelsOf(
        IReadOnlyDictionary<string, AiCollection> inventory,
        Func<string, bool> accept)
    {
        SortedSet<string> directories = [with(StringComparer.Ordinal)];

        foreach ((string path, AiCollection collection) in inventory)
        {
            if (collection is not AiCollection.EntryFile || !accept(path))
            {
                continue;
            }

            _ = directories.Add(RepositoryPaths.DirectoryOf(path));
        }

        return [.. directories];
    }

    // The `CLAUDE.md` of a `.claude/` directory that no other `.claude`
    // segment lies above: each of them is an entry file of its own, in
    // the ordinal order of the path.
    public static IReadOnlyList<string> ClaudeProjectFiles(IReadOnlyDictionary<string, AiCollection> inventory)
    {
        SortedSet<string> entries = [with(StringComparer.Ordinal)];

        foreach ((string path, AiCollection collection) in inventory)
        {
            if (collection is not AiCollection.EntryFile || !EntryFiles.IsProjectFile(path))
            {
                continue;
            }

            _ = entries.Add(path);
        }

        return [.. entries];
    }
}
