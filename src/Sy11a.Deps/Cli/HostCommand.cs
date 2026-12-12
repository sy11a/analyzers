using System.CommandLine;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.Cli;

// `sy11a-deps host` (case 0011 R-060): the installed runtimes and SDKs
// of the host against the mirror's release metadata, through the
// pipeline `check` runs too (R-061) — what that pipeline reads, and
// why in that order, is written on `HostRun`. What survives it is
// compared — SYV0020 behind a security patch past its deadline, SYV0021
// past end of support (R-080) — a refusal is the report of its gate
// error, and the verdict becomes the report through `DepsReports.Host`.
internal static class HostCommand
{
    public static Command Build(TimeProvider time, MirrorOptions mirror, HostOptions host)
    {
        Option<string?> output = new("--output", "-o")
        {
            Description = "Path of the SARIF report",
        };

        Command command = new("host", "Check the installed runtimes and SDKs of the host against the mirror's release metadata")
        {
            output,
        };

        command.SetAction(parseResult => Invoke(parseResult.GetValue(output), time, mirror, host));

        return command;
    }

    // The run reads the machine, not a repository: the root of its
    // report is the directory it starts in (R-060). Around the shared
    // pipeline this command only resolves that root and writes what
    // the pipeline answers — a refusal as its gate error, a verdict
    // through `DepsReports.Host` — and it names no extra channel of
    // its own.
    private static int Invoke(string? output, TimeProvider time, MirrorOptions mirror, HostOptions host)
    {
        string root = Directory.GetCurrentDirectory();
        string outputPath = CheckReportWriter.Writer.ResolveOutputPath(output, root, "host.sarif");

        HostRunResult run = HostRun.Evaluate(time, mirror, host, extraChannels: []);
        if (run.Refused)
        {
            return DepsRefusals.Report(run, outputPath, root);
        }

        return CheckReportWriter.Writer.WriteAndReport(DepsReports.Host(run.Verdict, run.Platform), outputPath, root);
    }
}
