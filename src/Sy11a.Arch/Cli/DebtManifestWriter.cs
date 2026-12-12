using System.Text;
using Sy11a.Gate.FileTree;

namespace Sy11a.Arch.Cli;

// The manifest write of the `debt` command, through the shared
// link-safe write of every gate (#874, #880): the bytes go to a fresh
// temp file beside the manifest and are moved over it — a rename on
// the same volume, never a cross-filesystem copy — so the operator can
// re-run the command without deleting the manifest first, and a
// process ended mid-write never leaves a truncated manifest behind.
// The optional `hasBom` preserves the original file's UTF-8 BOM so a
// manifest that was authored with one keeps one. A workspace that
// cannot hold the write — a link on the path below the repository
// root, a read-only checkout — is the refusal the caller names, with
// the one wording of every gate.
internal static class DebtManifestWriter
{
    public static TreeWriteRefusal? Write(string path, string contents, bool hasBom, string repositoryRoot)
    {
        byte[] body = Encoding.UTF8.GetBytes(contents);
        byte[] payload = hasBom ? [0xEF, 0xBB, 0xBF, .. body] : body;
        return TreeReportFile.Write(path, repositoryRoot, stream => stream.Write(payload, 0, payload.Length));
    }
}
