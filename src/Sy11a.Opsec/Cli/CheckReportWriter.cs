using Sy11a.Gate;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.Cli;

// Opsec's face of the shared report flow (#915): the flow itself - the path of the report
// file, the write of the SARIF file and of the Markdown, and the exit code of the write -
// lives in Sy11a.Gate's GateReportWriter, and this is the tool opsec writes as:
// `sy11a-opsec`, the version of its own assembly, stdout and stderr.
//
// On top of the shared flow sits the one stream the consumer exit-code contract asks
// for (case 0013 R-005): every exit 1 and 2 writes one stderr line per finding and per
// problem, `REFUSE <rule-id> <block|cannot-run> <detail>`, the detail masked and neutralised
// - a finding's message names the list entry only, and a problem's message was masked when it
// was built, so the detail holds no fragment and no matched text.
//
// The writer binds the shared flow with the source snippets off (R-013/R-024: never print
// matched text): the Markdown report of another gate reads the working-tree file at the
// finding's line and prints it, and for this gate that line is exactly the leak the gate
// exists to stop - no snippet is read or printed for any opsec finding. It binds the
// shared flow's shown-text mask too (M4 of the review over #1300 + #1305): the report's
// own paths - the `sarif: <path>` line, the SY-WORKSPACE refusal, the SARIF's
// originalUriBaseIds - are named text like any other this gate shows, and they go through
// the one mask; the opt-in is null for every other gate, whose bytes stay as they were.
internal sealed class CheckReportWriter : GateReportWriter
{
    // The name of the tool in the SARIF run and in the Markdown header.
    public const string ToolName = "sy11a-opsec";

    // The writer of opsec's reports: the shared flow, bound to the opsec tool.
    public static readonly CheckReportWriter Writer = new();

    private CheckReportWriter()
        : base(ToolName, typeof(CheckReportWriter).Assembly, showSourceSnippets: false, shownMask: static text => ProtectedText.Mask(text))
    {
    }

    // The report of a scanned run: the shared flow with the run's header block behind the
    // Markdown, and the REFUSE lines on stderr when the run failed. The report path is the
    // one --output named, or the default under the repository root.
    public int WriteAndRefuse(BuiltReport report, string? output, string repositoryRoot)
    {
        int exit = WriteAndReport(report.Report, ResolveOutputPath(output, repositoryRoot), repositoryRoot, report.Header);
        WriteRefuseLines(report.Report);
        return exit;
    }

    // The report of a run with no root: the shared flow for the unknown root - the start
    // directory is the boundary of the walk - and the REFUSE lines; such a run carries a
    // failure, so its exit code is 2.
    public int WriteRefusing(CheckReport report, string? output)
    {
        int exit = WriteForUnknownRoot(report, output, Directory.GetCurrentDirectory());
        WriteRefuseLines(report);
        return exit;
    }

    // The REFUSE lines of a failed run (R-005): findings block, problems are why the run
    // could not hold. A clean run writes none.
    private static void WriteRefuseLines(CheckReport report)
    {
        if (report.ExitCode is not (CheckExitCodes.Findings or CheckExitCodes.ToolFailure))
        {
            return;
        }

        foreach (Finding finding in report.Findings)
        {
            Console.Error.WriteLine($"REFUSE {finding.RuleId} block {ProtectedText.Detail(finding.Message)}");
        }

        foreach (ToolProblem problem in report.Problems)
        {
            Console.Error.WriteLine($"REFUSE {problem.Id} cannot-run {ProtectedText.Detail(problem.Message)}");
        }
    }
}
