namespace Sy11a.Arch.Cli;

// SYA1004 (#1233): whether a path the test builds from the repository root is
// a read of a repository file, the kind of read a test project declares.
//
// A read of a whole directory cannot be declared file by file, a path whose
// first segment the rule cannot name cannot be located in the repository, and
// a read of a build output is no read of a committed file: none of them is
// reported.
//
// File or directory (#1245): the name alone cannot tell. `src/Sy11a.Git` is a
// directory with a dot in its name, `LICENSE`, `Dockerfile` and
// `.githooks/pre-commit` are files without one. The rule decides in this
// order:
// 1. A path the source spells with a trailing separator names a directory.
// 2. A path that holds no wildcard and exists in the checkout is what the
//    checkout says it is: the rule runs on the repository it checks, so the
//    file system is the evidence.
// 3. A path the checkout does not hold (a file the change deletes, a fixture
//    the test writes, a pattern) is judged by its last segment: a wildcard may
//    name a file; a name with a dot or a well-known file name without one
//    (`LICENSE`, `Dockerfile`, `Makefile`, ...) names a file; any other name
//    names a directory.
internal static class RepositoryPathTarget
{
    // The file names a repository commonly holds without an extension.
    private static readonly HashSet<string> _dotlessFileNames =
    [
        with(StringComparer.OrdinalIgnoreCase),
        "AUTHORS",
        "CODEOWNERS",
        "Containerfile",
        "COPYING",
        "Dockerfile",
        "Gemfile",
        "Jenkinsfile",
        "LICENSE",
        "Makefile",
        "NOTICE",
        "Procfile",
        "README",
        "Vagrantfile",
    ];

    public static bool IsFileRead(RepositoryReadPath path, string repositoryRoot)
    {
        IReadOnlyList<string> segments = path.Segments;
        if (segments.Count is 0 || segments[0] == RepositoryReadPath.Wildcard || IsBuildOutput(segments))
        {
            return false;
        }

        return NamesFile(path, repositoryRoot);
    }

    private static bool NamesFile(RepositoryReadPath path, string repositoryRoot)
    {
        if (path.TrailingSeparator)
        {
            return false;
        }

        if (OnDisk(path.Segments, repositoryRoot) is { } isFile)
        {
            return isFile;
        }

        return NameNamesFile(path.Segments[^1]);
    }

    // What the checkout holds at the path: true for a file, false for a
    // directory, null when it holds neither or the path is a pattern. A path
    // that climbs out with `..` is not probed: the rule looks inside the
    // repository only.
    private static bool? OnDisk(IReadOnlyList<string> segments, string repositoryRoot)
    {
        if (RepositoryReadPath.AnyWildcard(segments) || segments.Contains("..", StringComparer.Ordinal))
        {
            return null;
        }

        string full = Path.Combine([repositoryRoot, .. segments]);
        if (Directory.Exists(full))
        {
            return false;
        }

        return File.Exists(full) ? true : null;
    }

    private static bool NameNamesFile(string segment)
    {
        return segment == RepositoryReadPath.Wildcard
            || segment.Contains('.', StringComparison.Ordinal)
            || _dotlessFileNames.Contains(segment);
    }

    // A read of a build output is not a read of a repository file: the output
    // is written by the build, never committed, and no change to a committed
    // file reaches it. The same directories the clone scan excludes
    // (`JscpdSources`).
    private static bool IsBuildOutput(IReadOnlyList<string> segments)
    {
        foreach (string segment in segments)
        {
            if (segment is "bin" or "obj" or ".git")
            {
                return true;
            }
        }

        return false;
    }
}
