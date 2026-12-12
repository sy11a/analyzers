namespace Sy11a.Gate.Workspace;

// A profile run's temp root, held for the run's lifetime
// (WorkspaceTempRoot.Open): the directory itself (FullPath, under the
// resolved TMPDIR, #1388) and the scope that hands the run's host-side
// children that resolved directory as their TMPDIR instead of the spelling
// (GateEnvironment.UseRunTempDirectory, #1391). Dispose ends the scope and
// removes the directory (a directory that cannot be removed is left behind,
// never fatal).
public sealed class WorkspaceRunTempRoot : IDisposable
{
    private readonly IDisposable _childTempDirectory;

    internal WorkspaceRunTempRoot(string fullPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(fullPath);
        FullPath = fullPath;
        _childTempDirectory = GateEnvironment.UseRunTempDirectory(Path.GetDirectoryName(fullPath) ?? fullPath);
    }

    public string FullPath { get; }

    public void Dispose()
    {
        _childTempDirectory.Dispose();
        WorkspaceTempRoot.Delete(FullPath);
    }
}
