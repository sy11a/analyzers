using Sy11a.Gate.Affected;

namespace Sy11a.Gate.Workspace;

// The creation of the temp root and the refusal of one that lies inside the
// repository live in AffectedTempRoot (R-004).
// The prefix names the tool's run (sy11a-lint passes "sy11a-profile-", arch
// passes its own); the gate's profile mode writes nothing into the
// repository's tree, and the refusal is the line that holds it. #1388: the
// root lives under the resolved TMPDIR, and a TMPDIR spelled or resolved
// through a link inside the repository is refused with the
// BuildSandboxException AffectedTempRoot throws (SY-SANDBOX, exit 2, in the
// WorkspaceAction prologue).
public static class WorkspaceTempRoot
{
    public static string Create(string repository, string prefix)
    {
        if (!AffectedTempRoot.TryCreateOutside(repository, prefix, out string tempRoot))
        {
            throw new WorkspaceException($"the temporary directory {tempRoot} lies inside the repository {repository}; profile mode writes nothing into the repository's tree; {AffectedTempRoot.TmpdirHint}");
        }

        return tempRoot;
    }

    public static void Delete(string tempRoot) => AffectedTempRoot.Delete(tempRoot);

    // The temp root for a profile run's lifetime (#1388, #1391): created as
    // Create does, the run's host-side children handed the directory it was
    // created under (the resolved TMPDIR) as their TMPDIR, and both undone
    // when the run disposes it.
    public static WorkspaceRunTempRoot Open(string repository, string prefix) => new(Create(repository, prefix));
}
