using Sy11a.Gate.Workspace;

namespace Sy11a.Arch.Cli;

// `check --changed --workspace <ws>` (case 0006, R-050 to R-053): the gate
// over the operator's changes in a repository the gate does not own. The
// flow mirrors lint's profile check: the workspace safety probe decides
// whether a report can be written into it (R-001 / R-004); `gate.json`
// is loaded through `WorkspaceSettings.LoadAsync`; the working-tree change
// is computed from gate.json's `targetBranch` (or `--base`); the solution
// gate.json names is loaded through `ArchLoader` with `ProfileLoad`
// pointing at `<ws>/architecture.yaml`; the changed `.cs` files are
// walked through `ArchProfileWalk` (R-052 / R-053, SYA0001 / SYA0002 /
// SYA0005); SYA1003 is gated in profile mode too (R-052): a cycle with
// an internal edge not covered by debt fails whatever lines the change
// touches, and rides with the symbol-wide failing findings through the
// walk; the findings are classified against the change (R-011) and
// the report is written to `<ws>/reports/<stamp>-arch.json|md` (R-004 /
// R-005, `WorkspaceTool("sy11a-arch", "arch", 20)`). The SYA0005 path
// reads each changed file at `BaseSha` when it produced at least one
// debt-only candidate in the head, and emits SYA0005 for every
// candidate none of whose debt edges is in the file's base set
// (R-052, S-5).
//
// The command's body lives in `ArchProfileCheckAction` (the CLI layer,
// because it reads the command line); this type holds the tool's
// descriptor and its error-report writer.
internal static class ArchProfileCheck
{
    // The arch tool's descriptor for the shared report writer: the
    // Markdown status line opens with "sy11a-arch: ", the file pair
    // suffix is "arch" (lint's is "check"), and the newest 20 pairs of
    // this tool's suffix survive a write.
    private static readonly WorkspaceTool _archTool = new(
        Name: "sy11a-arch",
        FileSuffix: "arch",
        ReportsKept: 20);

    // Arch stamps its name into the JSON `tool:` field of its error reports
    // (lint passes null so its JSON stays byte-identical to today). The
    // shared error-report writer is the one place every profile-mode
    // command routes its R-005 shape errors through (#525).
    internal static WorkspaceErrorReport ErrorReport { get; } = new(_archTool, reportTool: _archTool.Name);
}
