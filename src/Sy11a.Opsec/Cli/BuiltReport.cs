using Sy11a.Gate;

namespace Sy11a.Opsec.Cli;

// The report of one run together with the header block the shared flow prints after it
// (RunHeader): a failure the command line or the load found carries no header, every scanned
// run carries one (R-013).
internal sealed record BuiltReport(CheckReport Report, string Header);
