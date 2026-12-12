using System.Reflection;
using Sy11a.Gate;

namespace Sy11a.Deps.Cli;

// Deps' face of the shared report flow (#915): the flow itself — the
// path of the report file, the write of the SARIF file and of the
// Markdown, and the exit code of the write — lives in Sy11a.Gate's
// GateReportWriter, and this is the tool Deps writes as: `sy11a-deps`,
// the version of Deps' own assembly, stdout and stderr.
//
// Deps writes two reports, and the shared flow names the file of each:
// `check.sarif` for the scan and `host.sarif` for the host report. The
// name is a parameter of the shared flow, not a second copy of it.
//
// The reasoning about the untrusted tree — why a link below the
// repository root is refused and how the write avoids it — lives on
// TreeReportFile.
//
// Deps' writer is the shared writer itself, bound to Deps' tool. A
// caller names `CheckReportWriter` and never the shared type: the
// coupling of the caller does not grow with the fold (SYA0103, 0003
// R-050).
internal sealed class CheckReportWriter : GateReportWriter
{
    // The name of the tool in the SARIF run and in the Markdown header.
    public const string ToolName = "sy11a-deps";

    // The writer of Deps' reports: the shared flow, bound to Deps' tool.
    public static readonly CheckReportWriter Writer = new(ToolName, typeof(CheckReportWriter).Assembly);

    private CheckReportWriter(string toolName, Assembly assembly)
        : base(toolName, assembly)
    {
    }
}
