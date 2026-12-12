using Sy11a.Gate;

namespace Sy11a.Deps.Cli;

// The refusals of a deps run as one report (case 0011 R-060, R-061,
// R-062): `host` and `check` run the same pipeline and refuse the same
// way — the same stderr lines, the same ToolProblems, the same exit 2
// — wherever it ran, so a refusal reads alike under `host.sarif` and
// `check.sarif`. The report of a refusal carries the settings the run
// was refused under, when the run knew them (issue #968): a refused run
// shows the deviations it ran with, as a clean run does. A refusal
// before the settings were read carries none. `host` has no settings
// of its own, so its refusals carry none either.
internal static class DepsRefusals
{
    // The refused run as one report: the SYV-HOST refusal carries its
    // one message, the SYV-MIRROR refusals their problems, each under
    // its own id. The settings are the ones the run was refused under
    // (null when the run knew none): the report carries them, so a
    // reader sees the deviations the refusal happened under.
    public static int Report(HostRunResult run, string outputPath, string root, IReadOnlyList<ReportSetting>? settings = null)
    {
        return run.ErrorId == GateErrors.Host
            ? ReportProblem(GateErrors.Host, run.Messages[0], outputPath, root, settings)
            : ReportProblems(GateErrors.Mirror, run.Messages, outputPath, root, settings);
    }

    // The refused run of one problem: one stderr line and one ToolProblem,
    // through the same writer, so the header says what the exit code says.
    // The message is the platform's refusal, and it quotes the platform's
    // own output raw — Inputs cannot use ShownText — so the cap is applied
    // here, `ShownText.Of` before the line and the ToolProblem are
    // composed (review 1.3-r1, item 8). The stderr line is shown through
    // `ShownText.Clean`, which removes the controls and keeps the length:
    // a problem may quote the mirror's downloaded data or the platform's
    // own output, raw on the terminal (review 1.2-r1, item 7), and a
    // composed line must not be cut short a second time and lose its
    // reason (review 1.2-r2, item N3); the report writer escapes the
    // ToolProblem itself. The settings are the ones the run was refused
    // under (null when the run knew none): the report carries them.
    public static int ReportProblem(string error, string message, string outputPath, string root, IReadOnlyList<ReportSetting>? settings = null)
    {
        string capped = ShownText.Of(message);
        Console.Error.WriteLine($"{CheckReportWriter.ToolName}: {error}: {ShownText.Clean(capped)}");
        return CheckReportWriter.Writer.WriteAndReport(
            DepsReports.Error(new ToolProblem(error, capped), settings), outputPath, root);
    }

    // The refused run of many problems — the mirror's, or the head's
    // target frameworks under SYV-TFM: one stderr line and one
    // ToolProblem per problem, all under the one gate error. Each
    // message quotes repository or mirror text, and every source caps
    // its own pieces before it composes — the head read quotes
    // through `RepositoryText` (80 characters a piece), the gate's own
    // tree-listing rules through the gate's sanitiser (300 characters
    // a piece), the mirror through its `ShownText.Of`, git's words by
    // the runner's output caps — so the composed message is bounded
    // already. Only `ShownText.Clean`
    // is applied here, never a cut of the whole message: a cut is
    // what dropped the reason off the end of messages that quote
    // their values in the middle (review 1.4, item 6). The settings
    // are the ones the run was refused under (null when the run knew
    // none): the report carries them.
    public static int ReportProblems(string error, IReadOnlyList<string> problems, string outputPath, string root, IReadOnlyList<ReportSetting>? settings = null)
    {
        List<ToolProblem> reported = [];
        foreach (string message in problems)
        {
            string cleaned = ShownText.Clean(message);
            Console.Error.WriteLine($"{CheckReportWriter.ToolName}: {error}: {cleaned}");
            reported.Add(new ToolProblem(error, cleaned));
        }

        return CheckReportWriter.Writer.WriteAndReport(DepsReports.Error(reported, settings), outputPath, root);
    }
}
