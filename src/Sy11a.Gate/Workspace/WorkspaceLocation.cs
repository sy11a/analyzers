namespace Sy11a.Gate.Workspace;

// Workspace safety checks shared between sy11a-lint and (later) sy11a-arch:
// the workspace must be outside the repository gate.json names before any
// report is written into it (R-001 / R-004), and the workspace must not sit
// inside any git work tree before gate.json has been loaded - so a bad
// gate.json still produces a SY-WORKSPACE report in <ws>/reports rather than
// writing somewhere the gate cannot vouch for.
public static class WorkspaceLocation
{
    // R-001 / R-004: profile mode writes nothing into the repository, and the
    // workspace is the only place reports/* goes. Resolved through
    // PathHelper.ResolveFinal so a symlinked workspace inside the repository
    // (or the equal case, workspace == repository) is refused the same way a
    // lexical one would be. A caller must not write reports into the
    // workspace until this check has passed; a workspace inside the
    // repository never sees its reports/* written.
    public static void EnsureOutsideRepository(string workspaceFullPath, string repositoryRoot)
    {
        if (PathHelper.ResolveFinal(workspaceFullPath) is not { } workspaceResolved
            || PathHelper.ResolveFinal(repositoryRoot) is not { } repositoryResolved)
        {
            throw new WorkspaceException($"the workspace {workspaceFullPath} or the repository {repositoryRoot} cannot be resolved ({PathHelper.UnresolvableReason})");
        }

        if (!IsInsideOrEqual(workspaceResolved, repositoryResolved))
        {
            return;
        }

        throw new WorkspaceException($"the workspace {workspaceFullPath} must not be inside the repository {repositoryRoot}");
    }

    private static bool IsInsideOrEqual(string path, string repository)
        => PathHelper.PathsEqual(path, repository) || PathHelper.IsUnder(path, repository);

    // Whether the workspace sits inside any git work tree before gate.json has
    // been loaded. Resolved through PathHelper.ResolveFinal so a symlinked
    // workspace is treated the same as its lexical target; walks from that
    // resolved path to the file system root and checks each directory for
    // a `.git` entry (directory OR file - worktrees and submodules carry a
    // `.git` file pointing back at the main repo), with no break at mount
    // points (a workspace on a separate mount nested inside the repository
    // is still unsafe). The resolved workspace is also treated as inside
    // a repository when it has a `.git` path segment (the workspace itself
    // is `.git` or sits below one). The probe NEVER throws: any
    // IO / argument / not-supported exception during resolution or the walk
    // returns true (fail closed, mirroring PathHelper's catch lists - minus
    // SecurityException, which isn't thrown by file IO on .NET Core) so a
    // workspace that the probe cannot vouch for is treated as inside a
    // repository and the report goes to stdout instead of being written
    // somewhere we cannot vouch for.
    public static bool IsInsideAnyRepository(string workspaceFullPath)
    {
        string? resolved;
        try
        {
            resolved = PathHelper.ResolveFinal(workspaceFullPath);
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
        catch (NotSupportedException) { return true; }
        catch (ArgumentException) { return true; }

        if (resolved is null)
        {
            return true;
        }

        if (HasGitSegment(resolved))
        {
            return true;
        }

        string? current = resolved;
        while (current is not null)
        {
            string gitEntry = Path.Combine(current, ".git");
            if (Directory.Exists(gitEntry) || File.Exists(gitEntry))
            {
                return true;
            }

            try
            {
                current = Directory.GetParent(current)?.FullName;
            }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
            catch (NotSupportedException) { return true; }
            catch (ArgumentException) { return true; }
        }

        return false;
    }

    private static bool HasGitSegment(string path)
    {
        foreach (string segment in path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is ".git")
            {
                return true;
            }
        }

        return false;
    }
}