using System.Reflection;

namespace Sy11a.Gate;

// The one report writer of every gate (#915): the tool a gate writes its
// report as, the path of the report file, and the write itself — the
// SARIF file through SarifReportFile, and through TreeReportFile under
// it — with the exit code the write returns.
//
// The gates used to hold a copy of this flow each — CheckReportWriter in
// sy11a-arch, sy11a-test, sy11a-deps and sy11a-git — and the copies
// folded into this class, so the order of the steps cannot drift between
// the gates. What a gate keeps is the tool it writes as: its name, the
// version of its own assembly, and the writers the run's text goes to.
//
// The console is read per write, not once: a run that redirects it — a
// test, a host that captures the output — is seen by the write.
//
// A gate binds it by deriving from it — `CheckReportWriter` in every
// gate — so the gate's own writer *is* the shared writer, bound to the
// gate's tool. The caller of a gate names the gate's own type and never
// this one: the flow is shared, the type a caller is coupled with is
// the gate's (SYA0103, 0003 R-050).
public class GateReportWriter
{
    // The name of the report file under the artifacts directory of the
    // repository root: the `check` report of a gate.
    public const string CheckFileName = "check.sarif";

    private readonly string _toolName;
    private readonly Assembly _assembly;
    private readonly bool _showSourceSnippets;
    private readonly Func<string, string>? _shownMask;

    // The writer of a gate's report: the name of the tool in the SARIF run
    // and in the Markdown header, the assembly the version is read
    // off — the gate's own — and whether the Markdown report may read and
    // print the matched source line of a finding (`ShowSourceSnippets`,
    // default true, the report every gate writes today). A gate whose
    // findings must never carry the text they found — the matched line is
    // itself the leak the opsec gate exists to stop — binds the writer
    // with it off, and no snippet is read or printed for any finding.
    // `shownMask` (opt-in, null by default) is the mask of the paths the
    // report itself carries — the `sarif: <path>` line, the SY-WORKSPACE
    // refusal, the SARIF's originalUriBaseIds (M4 of the review over
    // #1300 + #1305): a gate whose repository root is named text binds
    // one, and a gate that binds none writes the same bytes as before.
    // The constructor is protected: a gate binds the writer by deriving
    // from it, so the type is not meant to be built directly.
    protected GateReportWriter(string toolName, Assembly assembly, bool showSourceSnippets = true, Func<string, string>? shownMask = null)
    {
        ArgumentNullException.ThrowIfNull(toolName);
        ArgumentNullException.ThrowIfNull(assembly);
        _toolName = toolName;
        _assembly = assembly;
        _showSourceSnippets = showSourceSnippets;
        _shownMask = shownMask;
    }

    // The path of the report file: the one the caller names, or the
    // default under the repository root — `artifacts/<tool>/<fileName>`.
    // Nothing is created here: the write creates the directory, after
    // the walk for links has cleared the path. See SarifReportFile.
    public string ResolveOutputPath(string? output, string repositoryRoot, string fileName = CheckFileName)
        => SarifReportFile.ResolveOutputPath(output, repositoryRoot, Tool(), fileName);

    // The report of the run: the SARIF file through the link-safe write,
    // the Markdown on stdout — the report and, after it, the extra
    // sections the run prints — and the SARIF path as the last line. The
    // exit code is the write's own. See SarifReportFile.
    public int WriteAndReport(CheckReport report, string outputPath, string repositoryRoot, string reportSections = "")
        => SarifReportFile.WriteAndReport(report, outputPath, repositoryRoot, Tool(), reportSections, _showSourceSnippets);

    // The same report, with the answer of the write beside the exit code:
    // whether the SARIF file landed. See SarifReportFile.Write.
    public ReportWriteResult Write(CheckReport report, string outputPath, string repositoryRoot, string reportSections = "")
        => SarifReportFile.Write(report, outputPath, repositoryRoot, Tool(), reportSections, _showSourceSnippets);

    // The report of a run whose root of the repository is unknown: no
    // default SARIF — a fully qualified `--output` is still written,
    // with the start directory as the boundary of the walk, and the
    // last line of stdout says there is no SARIF. See SarifReportFile.
    public int WriteForUnknownRoot(CheckReport report, string? output, string start)
        => SarifReportFile.WriteForUnknownRoot(report, output, start, Tool(), _showSourceSnippets);

    // The tool of the run, as the shared flow names it - with the gate's
    // own shown-text mask when it bound one, so every path the flow prints
    // goes through it.
    private SarifReportTool Tool()
        => SarifReportTool.For(_toolName, _assembly, Console.Out, Console.Error, _shownMask);
}
