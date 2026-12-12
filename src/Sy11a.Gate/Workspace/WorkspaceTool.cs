namespace Sy11a.Gate.Workspace;

// The per-tool descriptor WorkspaceReportWriter needs to give two callers
// (today sy11a-lint, soon sy11a-arch, sharing one R-001 report folder)
// their own naming and pruning: Name is what the Markdown status line
// opens with ("sy11a-lint: ..." / "sy11a-arch: ..."), FileSuffix is the
// per-tool pair suffix that names files ("*-check.json", "*-arch.json") and
// is also the suffix the pruner matches, so each tool only deletes its own
// old pairs and leaves the other's reports alone, and ReportsKept is how
// many newest pairs of that tool's suffix survive a write.
public sealed record WorkspaceTool(string Name, string FileSuffix, int ReportsKept);