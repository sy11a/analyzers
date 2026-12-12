namespace Sy11a.Gate.Workspace;

// A workspace condition (#293, R-002 / R-004) that is a caller problem, not an
// exception the tool cannot recover from: gate.json missing, malformed, or
// semantically wrong (a repository that is not a git work-tree root, a
// solution that is not in it, a build.tool other than 'dotnet', an MSBuild
// identifier that fails the allow-list, an engine.version that does not match
// the running tool); a workspace the gate has confirmed it must not write
// into (it sits inside the repository gate.json names). Callers report it
// as the SY-WORKSPACE problem.
public sealed class WorkspaceException : Exception
{
    public WorkspaceException(string message)
        : base(message)
    {
    }

    public WorkspaceException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}