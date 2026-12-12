using System.Text;
using Sy11a.Gate.FileTree;

namespace Sy11a.Deps.Cli;

// The document of the scan on disk (case 0011 R-063): the bytes the
// run built, written whole — to the file the caller names, the parent
// directories created, the bytes written to a temp file in the
// target's own directory and renamed over it, the link-safe write of
// the gate (`TreeReportFile`, the one every report of the fleet goes
// through), so a reader sees the previous document whole or the new
// one whole — or to stdout. A workspace that cannot hold the document
// is a refusal of the run: the message of the gate's own refusal, and
// the caller turns it into the run's exit code.
internal static class ScanDocumentFile
{
    // The document written, or the message of a workspace that cannot
    // hold it: the refusal of the gate's write, named by its own
    // words. Null when the document is there.
    public static async Task<string?> WriteAsync(string? output, byte[] document, CancellationToken ct)
    {
        if (output is null)
        {
            await Console.Out.WriteAsync(Encoding.UTF8.GetString(document).AsMemory(), ct).ConfigureAwait(false);
            return null;
        }

        string outputFullPath = Path.GetFullPath(output);

        // The tree of the report is the directory it is written in: the
        // document is the fleet's report and not a run's, so it lies
        // outside every repository the scan read, and the way to it is
        // the caller's choice — followed as named, like every path
        // outside the tree of the gate.
        string directory = Path.GetDirectoryName(outputFullPath) ?? ".";
        TreeWriteRefusal? refusal = TreeReportFile.Write(
            outputFullPath,
            directory,
            stream => stream.Write(document, 0, document.Length));
        return refusal?.Message;
    }
}
