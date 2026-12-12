using Sy11a.Gate.FileTree;

namespace Sy11a.Gate;

// The shared SARIF report flow of every gate (#794 PR2): the report file
// path resolution and the write-to-stdout / write-to-SARIF flow, so every
// report a gate writes goes the same way — one SARIF 2.1.0 run of the
// gate's own tool name, the Markdown on stdout and the path of the SARIF
// file on the last line.
//
// A report ends with `sarif: <path>`, or with `sarif: none (<reason>)`
// when the run refused to write it or wrote none because the root of the
// repository is unknown (`ReportWithoutSarif`, `WriteForUnknownRoot`).
//
// A gate that prints more than the report — extra Markdown sections
// after it — hands them to `WriteAndReport`, and they go to stdout
// between the report and the last `sarif:` line, on a clean run and on
// a refusal alike, so an agent reads the same sections either way.
//
// The file itself lands through TreeReportFile, the link-safe write: the
// tree of the repository is untrusted, and a link below its root — a
// directory on the way to the report, or the report file itself — would
// carry the write outside it. A link outside the tree is followed on
// purpose: the caller named that path, and the untrusted input is the
// checkout, not the path.
//
// A workspace that cannot hold the report (a tracked file named
// `artifacts`, a read-only checkout) is a problem of the run, not a crash
// of the tool: the run names it on stderr with the shared SY-WORKSPACE
// id, prints the error report on stdout with a last `sarif: none (…)`
// line, and stops with exit 2.
public static class SarifReportFile
{
    // The reason the last stdout line carries when the root of the
    // repository is unknown and no SARIF was written: an agent that reads
    // only stdout sees why.
    public const string UnknownRootReason = "the root of the repository is unknown";

    // The problem id of a workspace that cannot hold the report.
    public const string WorkspaceProblemId = "SY-WORKSPACE";

    // The path of the SARIF file: the one the caller names, or the default
    // under the repository root — `check.sarif` for check, `host.sarif` for
    // host. A relative path is relative to the repository root, so a run
    // always writes where the contract says.
    //
    // The path is only resolved here, and nothing is created: the
    // directory comes with the write, after the walk for links has cleared
    // the path (review 1.1-r1, MAJOR 1).
    public static string ResolveOutputPath(string? output, string repositoryRoot, SarifReportTool tool, string fileName)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(fileName);

        string named = output ?? Path.Join(repositoryRoot, "artifacts", tool.Name, fileName);
        return Path.GetFullPath(Path.IsPathFullyQualified(named) ? named : Path.Join(repositoryRoot, named));
    }

    // The report of the run: the output path is cleared for links, the
    // directory is created, the SARIF is written, and the Markdown goes to
    // stdout with the SARIF path as the last line. The exit code is the
    // report's own.
    //
    // `reportSections` is the extra Markdown a gate prints after the
    // report, before the last `sarif:` line — and a run that refuses to
    // write the file prints it after the error report all the same.
    //
    // `showSourceSnippets` names whether the Markdown report may read and
    // print the matched source line of a finding (default true). A gate
    // whose findings must never carry the text they found turns it off.
    //
    // Any step that fails — a link on the path, a segment that cannot be
    // read, a directory that cannot be created, a write that does not go
    // through — is a SY-WORKSPACE refusal with exit 2, for every output
    // path, the default one and the explicit one alike.
    public static int WriteAndReport(
        CheckReport report,
        string outputPath,
        string repositoryRoot,
        SarifReportTool tool,
        string reportSections = "",
        bool showSourceSnippets = true)
        => Write(report, outputPath, repositoryRoot, tool, reportSections, showSourceSnippets).ExitCode;

    // The same report flow as `WriteAndReport`, with the answer of the
    // write beside the exit code: whether the SARIF file landed. A caller
    // whose report is an error report reads the landing here, because the
    // exit code of a landed error report is the code of a refusal.
    public static ReportWriteResult Write(
        CheckReport report,
        string outputPath,
        string repositoryRoot,
        SarifReportTool tool,
        string reportSections = "",
        bool showSourceSnippets = true)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(outputPath);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(reportSections);

        TreeWriteRefusal? refusal = TreeReportFile.Write(
            outputPath,
            repositoryRoot,
            stream => SarifReportWriter.Write(report, repositoryRoot, tool.Version, stream, tool.Name, tool.ShownMask));
        if (refusal is not null)
        {
            return new ReportWriteResult(Refuse(report, repositoryRoot, refusal, tool, reportSections, showSourceSnippets), Landed: false);
        }

        tool.Stdout.Write(MarkdownReport.Render(report, repositoryRoot, toolName: tool.Name, showSourceSnippets: showSourceSnippets));
        tool.Stdout.Write(reportSections);
        tool.Stdout.WriteLine($"sarif: {tool.Shown(outputPath)}");
        return new ReportWriteResult(report.ExitCode, Landed: true);
    }

    // The report of a run whose root of the repository is unknown: the
    // Markdown report goes to stdout and the last line of stdout says there
    // is no SARIF, in the form `Refuse` uses. The root of the repository is
    // unknown, so there is no place the contract names for the report, and
    // the run writes nothing under a directory that may not be a repository:
    // this creates no file and no directory.
    public static int ReportWithoutSarif(CheckReport report, string repositoryRoot, string reason, SarifReportTool tool, bool showSourceSnippets = true)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(tool);

        tool.Stdout.Write(MarkdownReport.Render(report, repositoryRoot, toolName: tool.Name, showSourceSnippets: showSourceSnippets));
        tool.Stdout.WriteLine($"sarif: none ({tool.Shown(reason)})");
        return report.ExitCode;
    }

    // A run whose root of the repository is unknown writes no SARIF (issue
    // #702) unless the caller names a fully qualified `--output`: a
    // relative one has no root to be relative to, and is ignored. The
    // report of the run names the problem, and the run stops.
    //
    // The caller named an absolute `--output`: the SARIF is written there,
    // and the link walk is bounded by the start directory — the directory
    // the run started in, which is all the run knows.
    public static int WriteForUnknownRoot(CheckReport report, string? output, string start, SarifReportTool tool, bool showSourceSnippets = true)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(tool);

        if (output is null || !Path.IsPathFullyQualified(output))
        {
            return ReportWithoutSarif(report, start, UnknownRootReason, tool, showSourceSnippets);
        }

        return WriteAndReport(report, Path.GetFullPath(output), start, tool, showSourceSnippets: showSourceSnippets);
    }

    // The refused run: the problem is named on stderr, and stdout carries
    // the error report — the report of the run with the problem added, the
    // status the error — so the header does not say "clean" while the exit
    // code is 2, and the last line says that there is no SARIF and why.
    // The report sections of the run go after the error report, so an
    // agent sees them on a refusal as on a clean run. The refusal's words
    // go through the tool's shown-text mask when it bound one: the message
    // names the report path, and the path is named text like any other
    // (M4 of the review over #1300 + #1305).
    private static int Refuse(
        CheckReport report,
        string repositoryRoot,
        TreeWriteRefusal refusal,
        SarifReportTool tool,
        string reportSections,
        bool showSourceSnippets)
    {
        CheckReport errorReport = report with
        {
            Status = CheckStatus.Error,
            ExitCode = CheckExitCodes.ToolFailure,
            Problems = [.. report.Problems, new ToolProblem(WorkspaceProblemId, tool.Shown(refusal.Message))],
        };

        tool.Stderr.WriteLine($"{tool.Name}: {WorkspaceProblemId}: {tool.Shown(refusal.Message)}");
        tool.Stdout.Write(MarkdownReport.Render(errorReport, repositoryRoot, toolName: tool.Name, showSourceSnippets: showSourceSnippets));
        tool.Stdout.Write(reportSections);
        tool.Stdout.WriteLine($"sarif: none ({tool.Shown(refusal.Reason)})");
        return CheckExitCodes.ToolFailure;
    }
}
