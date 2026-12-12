using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// Which of a change set's paths the vacuity base tree takes from the head (#1120, R-103). Pure: no file is
// read, no process starts. The base tree is the base commit's checkout; a changed path inside a production
// project stays at its base version, every other changed path (test projects, test support, fixtures,
// Directory.*.props, global.json, solution and nuget files) is laid over from the head working tree, or
// deleted when the head no longer has it. A path that cannot be a safe repository-relative name (rooted, a
// "." or ".." segment, a path into .git) is refused and the caller fails closed: nothing is laid over a tree
// by a name it cannot trust.
internal sealed record BaseTreeOverlayPlan(IReadOnlyList<string> HeadPaths, IReadOnlyList<string> Refused)
{
    public static BaseTreeOverlayPlan Build(
        IReadOnlyList<string> changedFiles,
        IReadOnlyCollection<string> projectDirectories,
        IReadOnlyCollection<string> productionDirectories)
    {
        ArgumentNullException.ThrowIfNull(changedFiles);
        ArgumentNullException.ThrowIfNull(projectDirectories);
        ArgumentNullException.ThrowIfNull(productionDirectories);

        List<string> head = [];
        List<string> refused = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (string changed in changedFiles)
        {
            string path = changed.Replace('\\', '/');
            if (!IsSafe(path))
            {
                refused.Add(changed);
                continue;
            }

            if (!seen.Add(path))
            {
                continue;
            }

            string? owner = TestChangeAnalyzer.DeepestContaining(projectDirectories, path);
            if (owner is not null && productionDirectories.Contains(owner, StringComparer.Ordinal))
            {
                continue;
            }

            head.Add(path);
        }

        return new BaseTreeOverlayPlan(head, refused);
    }

    private static bool IsSafe(string path)
    {
        if (path.Length is 0 || PathHelper.IsAbsolutePath(path) || path.Contains('\0', StringComparison.Ordinal))
        {
            return false;
        }

        foreach (string segment in path.Split('/'))
        {
            if (segment.Length is 0 || segment is "." or ".." || string.Equals(segment, ".git", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}
