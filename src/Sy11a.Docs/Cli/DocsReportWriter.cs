using Sy11a.Gate;

namespace Sy11a.Docs.Cli;

// Docs' face of the shared report flow (#794 PR2): the path resolution and
// the write-to-stdout / write-to-SARIF flow of every report `sy11a-docs`
// writes live in Sy11a.Gate's SarifReportFile, and this is the tool it
// names — `sy11a-docs`, the version of its own assembly, stdout and
// stderr. The reasoning about the untrusted tree — why a link below the
// repository root is refused and how the write avoids it — lives on
// TreeReportFile.
internal static class DocsReportWriter
{
    // The name of the tool in the SARIF run and in the Markdown header.
    public const string ToolName = "sy11a-docs";

    // The report of the run: the SARIF file at the path the caller
    // resolved, the Markdown on stdout and the path of the SARIF file on
    // the last line of stdout. See SarifReportFile.
    public static int WriteAndReport(
        CheckReport report,
        string outputPath,
        string repositoryRoot,
        TextWriter stdout,
        TextWriter stderr)
        => SarifReportFile.WriteAndReport(report, outputPath, repositoryRoot, Tool(stdout, stderr));

    // The report of a run whose root of the repository is unknown: the
    // Markdown report goes to stdout and the last line of stdout says
    // there is no SARIF. See SarifReportFile.
    public static int ReportWithoutSarif(CheckReport report, string repositoryRoot, string reason, TextWriter stdout)
        => SarifReportFile.ReportWithoutSarif(report, repositoryRoot, reason, Tool(stdout, TextWriter.Null));

    // The report of a run whose root of the repository is unknown (issue
    // #702): no SARIF unless the caller names a fully qualified `--output`,
    // which is written with the start directory as the boundary of the
    // walk. See SarifReportFile.
    public static int WriteForUnknownRoot(
        CheckReport report,
        string? output,
        string start,
        TextWriter stdout,
        TextWriter stderr)
        => SarifReportFile.WriteForUnknownRoot(report, output, start, Tool(stdout, stderr));

    // The path of the SARIF file: the one the caller names, or the
    // default under the repository root. See SarifReportFile.
    public static string ResolveOutputPath(string? output, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        return SarifReportFile.ResolveOutputPath(output, repositoryRoot, Tool(TextWriter.Null, TextWriter.Null), "check.sarif");
    }

    // The tool of the run, as the shared flow names it.
    private static SarifReportTool Tool(TextWriter stdout, TextWriter stderr)
        => SarifReportTool.For(ToolName, typeof(DocsReportWriter).Assembly, stdout, stderr);
}
