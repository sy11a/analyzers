using Sy11a.Gate.Workspace;

namespace Sy11a.Lint.Cli.Profile;

// The lint-side facade over Sy11a.Gate.Workspace's WorkspaceReportWriter:
// the lint's descriptors and its Markdown render, so callers do not have to
// know about the per-tool descriptor (the write itself goes through
// WorkspaceErrorReport.WriteReport, which re-checks the workspace pin, #1447). Tool pins the lint descriptor (name
// "sy11a-lint", file suffix "check", ProfileDefaults.ReportsKept pairs) and
// is the same value for every lint profile-mode call.
internal static class ProfileReportWriter
{
    internal static readonly WorkspaceTool Tool = new("sy11a-lint", "check", ProfileDefaults.ReportsKept);

    // The census's own descriptor (#494 item 4): its error reports are named
    // and pruned apart from check's. The census is a mode of check now
    // (#1229), so the display name names the command line that runs it
    // ("sy11a-lint check --census"). The file suffix stays "census" and the
    // kept-pair count with it: the on-disk contract (the report pair names,
    // the pruning and the census folder) does not move with the display
    // name.
    internal static readonly WorkspaceTool CensusTool = new("sy11a-lint check --census", "census", ProfileDefaults.ReportsKept);

    public static string RenderMarkdown(ProfileReport report)
        => WorkspaceReportWriter.RenderMarkdown(report, Tool);
}