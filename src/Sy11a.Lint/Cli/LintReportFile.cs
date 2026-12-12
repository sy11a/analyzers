using Sy11a.Gate;

namespace Sy11a.Lint.Cli;

// Lint's face of the shared report flow (#794 PR2b): the path resolution
// and the write-to-stdout / write-to-SARIF flow of every report the tool
// writes live in Sy11a.Gate's SarifReportFile, and this is the tool it
// names — `sy11a-lint`, the version of its own assembly, stdout and
// stderr. The mutation summary rides along as the report's extra
// Markdown section, so it prints after the report on a clean run and on
// a refusal alike. The reasoning about the untrusted tree — why a link
// below the repository root is refused and how the write avoids it —
// lives on TreeReportFile.
internal static class LintReportFile
{
    // The name of the tool in the SARIF run and in the Markdown header.
    public const string ToolName = "sy11a-lint";

    // The path of the SARIF file: the one the caller names, or the
    // default under the repository root — `artifacts/sy11a-lint/check.sarif`.
    // Nothing is created here: the write creates the directory, after
    // the walk for links has cleared the path. See SarifReportFile.
    public static string ResolveOutputPath(string? output, string repositoryRoot)
        => SarifReportFile.ResolveOutputPath(output, repositoryRoot, Tool(), "check.sarif");

    // The report of the run: the SARIF file through the link-safe write,
    // the Markdown on stdout — the report and, after it, the mutation
    // summary — and the SARIF path as the last line. The exit code is
    // the one SarifReportFile hands back: the report's own, or 2 when
    // the write was refused. See SarifReportFile.
    public static int WriteAndReport(string mutationSummaryMarkdown, CheckReport report, string outputPath, string repositoryRoot)
        => SarifReportFile.WriteAndReport(report, outputPath, repositoryRoot, Tool(), mutationSummaryMarkdown);

    // The tool of the run, as the shared flow names it.
    private static SarifReportTool Tool()
        => SarifReportTool.For(ToolName, typeof(LintReportFile).Assembly, Console.Out, Console.Error);
}
