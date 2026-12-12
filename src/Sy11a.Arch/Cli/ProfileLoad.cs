namespace Sy11a.Arch.Cli;

// Profile mode's loader inputs (case 0006, R-050 to R-054): the manifest path
// from `ManifestLocation` (the workspace, not the repository root) and the
// build properties from gate.json. `ArchLoader.LoadAsync` receives one of
// these from a profile-mode command (`diagram --workspace` and
// `check --changed --workspace`), and `null` in repository mode (`pack`,
// `rules`, `similar`, `refs`, and the repository-mode branch of `diagram`
// and `init`). BuildProperties is nullable - gate.json may carry no
// build.properties - and the loader / restore code pass it straight
// through. Workspace is the profile workspace's full path, which the
// restore and the load sandboxes bind read-only and pin (#1447,
// ProfileWorkspaceBind).
//
// #1419: PinnedWorkspaceFiles are the workspace files a profile run reads -
// the manifest, gate.json and verdicts.yaml, all in the manifest's directory
// - which the repository pin holds as extra absolute paths, so a run whose
// sandboxed code changed them fails (the read-only bind of #1447 keeps the
// sandbox from writing them where the sandbox could reach them; the pin
// holds them where the gate cannot bind, the residual of #1456).
internal sealed record ProfileLoad(
    string ManifestPath,
    IReadOnlyDictionary<string, string>? BuildProperties,
    string Workspace)
{
    public IReadOnlyList<string> PinnedWorkspaceFiles
    {
        get
        {
            string workspace = Path.GetDirectoryName(Path.GetFullPath(ManifestPath))!;
            return [Path.GetFullPath(ManifestPath), Path.Combine(workspace, "gate.json"), Path.Combine(workspace, "verdicts.yaml")];
        }
    }
}
