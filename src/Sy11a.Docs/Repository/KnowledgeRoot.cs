namespace Sy11a.Docs.Repository;

// The knowledge root of a repository (case 0009 R-033): the index of the
// knowledge the repository holds. The setting of the repository names it
// when the repository has one; otherwise the gate looks for the index
// files it knows, in the order R-033 names them.
//
// A repository without a knowledge root has none: no file is a knowledge
// item, and the orphan signal of R-084 does not run.
internal static class KnowledgeRoot
{
    // The index files the gate knows, in the order of R-033.
    private static readonly string[] _knownIndexes =
    [
        "docs/okf/index.md",
        "docs/reference/index.md",
        "docs/reference/README.md",
    ];

    // The knowledge root of the snapshot: the setting of the repository
    // when it names one, the first tracked index file otherwise, and null
    // when the repository holds none.
    //
    // The setting is a path of the repository, and it must exist: the
    // loader of the settings refuses a path that does not (R-011).
    public static string? Detect(RepositorySnapshot snapshot, string? setting)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (!string.IsNullOrWhiteSpace(setting))
        {
            return setting;
        }

        foreach (string index in _knownIndexes)
        {
            if (snapshot.IsTracked(index))
            {
                return index;
            }
        }

        return null;
    }

    // The directory of the knowledge root: the directory that holds the
    // index file, or the root itself when the root names a directory. The
    // empty directory is the root of the repository: an index file at the
    // root of the repository makes the whole repository the knowledge
    // directory.
    public static string DirectoryOf(string knowledgeRoot)
    {
        ArgumentNullException.ThrowIfNull(knowledgeRoot);

        string root = knowledgeRoot.TrimEnd('/');
        if (!root.EndsWith(".md", StringComparison.Ordinal))
        {
            return root;
        }

        int slash = root.LastIndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? string.Empty : root[..slash];
    }
}
