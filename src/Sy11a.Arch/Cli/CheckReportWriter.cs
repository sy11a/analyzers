using System.Reflection;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// Arch's face of the shared report flow (#915): the flow itself — the
// path of the report file, the write of the SARIF file and of the
// Markdown, and the exit code of the write — lives in Sy11a.Gate's
// GateReportWriter, and this is the tool Arch writes as: `sy11a-arch`,
// the version of Arch's own assembly, stdout and stderr.
//
// The reasoning about the untrusted tree — why a link below the
// repository root is refused and how the write avoids it — lives on
// TreeReportFile.
//
// Arch's writer is the shared writer itself, bound to Arch's tool. A
// caller names `CheckReportWriter` and never the shared type: the
// coupling of the caller does not grow with the fold (SYA0103, 0003
// R-050).
internal sealed class CheckReportWriter : GateReportWriter
{
    // The name of the tool in the SARIF run and in the Markdown header.
    public const string ToolName = "sy11a-arch";

    // The writer of Arch's reports: the shared flow, bound to Arch's tool.
    public static readonly CheckReportWriter Writer = new(ToolName, typeof(CheckReportWriter).Assembly);

    private CheckReportWriter(string toolName, Assembly assembly)
        : base(toolName, assembly)
    {
    }
}
