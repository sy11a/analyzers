using System.Collections.Frozen;
using Sy11a.Gate.Affected;

namespace Sy11a.Gate.Workspace;

// R-010: the working-tree change computed by the profile run (the diff from
// merge-base(HEAD, base) to the working tree, plus the untracked files the
// build of a project would read). Shared by sy11a-lint and sy11a-arch so both
// tools compute the same change. Project directories come from the *.csproj
// files git sees (tracked or untracked, never ignored).
// An AffectedException is exit 2; there is no fallback to a full run.
public static class WorkspaceChange
{
    // MSBuild / Roslyn build-input file names whose directory matters (see
    // CountsAsUntracked, case 3). Compared case-insensitively; the matching
    // *.globalconfig is checked separately because it has no fixed name.
    private static readonly FrozenSet<string> _buildInputFileNames = new[]
    {
        "Directory.Build.props",
        "Directory.Build.targets",
        "Directory.Packages.props",
        "Directory.Build.rsp",
        ".editorconfig",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static async Task<WorkingTreeChange> ComputeAsync(string repository, string baseRef, string tempRoot, CancellationToken ct)
    {
        IReadOnlyList<string> workingTreeFiles = await GitChanges.ListWorkingTreeFilesAsync(repository, ct).ConfigureAwait(false);
        List<string> projectDirectories = CollectProjectDirectories(workingTreeFiles);
        return await GitChanges.GetWorkingTreeChangeAsync(
            repository,
            baseRef,
            path => CountsAsUntracked(path, projectDirectories),
            tempRoot,
            ct).ConfigureAwait(false);
    }

    private static List<string> CollectProjectDirectories(IReadOnlyList<string> workingTreeFiles)
    {
        List<string> directories = [];
        foreach (string file in workingTreeFiles)
        {
            if (file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                int lastSlash = file.LastIndexOf('/', StringComparison.Ordinal);
                directories.Add(lastSlash < 0 ? string.Empty : file[..(lastSlash + 1)]);
            }
        }

        return directories;
    }

    // An untracked file counts (R-010) when the build of a project would read
    // it:
    //   1. a *.cs file under a project directory ('/'-separated prefix match
    //      against the directory with its trailing slash; the empty directory,
    //      a csproj at the repository root, matches every path);
    //   2. a *.csproj file (it is under its own project directory by
    //      construction, so no further check is needed);
    //   3. a Directory.Build.props / Directory.Build.targets /
    //      Directory.Packages.props / Directory.Build.rsp / .editorconfig /
    //      *.globalconfig file whose directory is a project directory or an
    //      ancestor of one (where MSBuild / Roslyn pick them up).
    // File-name matching is case-insensitive; directory matching is ordinal.
    // Not covered: a file pulled in by an explicit <Import> from an untracked
    // path.
    private static bool CountsAsUntracked(string path, List<string> projectDirectories)
    {
        if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return IsUnderProjectDirectory(path, projectDirectories);
        }

        if (path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!IsBuildInputFileName(path))
        {
            return false;
        }

        return IsProjectDirectoryOrAncestor(path, projectDirectories);
    }

    // Case 1 of CountsAsUntracked: is `path` under one of the project
    // directories (each kept with a trailing '/'; the empty one, the
    // repository root, matches every path)?
    private static bool IsUnderProjectDirectory(string path, List<string> projectDirectories)
    {
        foreach (string directory in projectDirectories)
        {
            if (directory.Length is 0 || path.StartsWith(directory, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // Case 3 of CountsAsUntracked: is the file name one of the fixed
    // build-input names, or a *.globalconfig?
    private static bool IsBuildInputFileName(string path)
    {
        int lastSlash = path.LastIndexOf('/', StringComparison.Ordinal);
        string fileName = lastSlash < 0 ? path : path[(lastSlash + 1)..];

        return _buildInputFileNames.Contains(fileName)
            || fileName.EndsWith(".globalconfig", StringComparison.OrdinalIgnoreCase);
    }

    // Case 3 of CountsAsUntracked: is the directory of `path` (with trailing
    // '/', or empty for a repository-root file) a project directory or an
    // ancestor of one? That is, does some project directory start with that
    // directory prefix (ordinal)?
    private static bool IsProjectDirectoryOrAncestor(string path, List<string> projectDirectories)
    {
        int lastSlash = path.LastIndexOf('/', StringComparison.Ordinal);
        string directory = lastSlash < 0 ? string.Empty : path[..(lastSlash + 1)];

        foreach (string projectDirectory in projectDirectories)
        {
            if (projectDirectory.StartsWith(directory, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
