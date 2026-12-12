using System.Globalization;

namespace Sy11a.Gate.Workspace;

// The profile-mode error-report writer (R-005 shape): builds the error
// report, writes it into <ws>/reports (or, for a workspace not known safe to
// write into, puts the Markdown on stdout and the problem on stderr) and
// returns the exit code. Its own type so the profile commands, the
// `ProfileBuild` step, the census and the shared `WorkspaceAction` write
// their error reports through one place.
//
// `tool` drives WorkspaceReportWriter (the Markdown status line opens with
// `tool.Name`, the file pair suffix is `tool.FileSuffix`, the pruner keeps
// the newest `tool.ReportsKept` pairs of that suffix). `reportTool` is the
// value forwarded to ProfileReports.Error as the `tool:` argument of the
// JSON; lint passes null so its report stays byte-identical to today,
// arch passes its name. Keeping them separate lets the same error-report
// writer serve both.
public sealed class WorkspaceErrorReport(WorkspaceTool tool, string? reportTool)
{
    // The descriptor this writer names and prunes its reports by.
    public WorkspaceTool Tool => tool;

    // Writes the report only when workspaceWritable is true; otherwise the
    // error goes to stdout/stderr only (WriteUnsafeWorkspaceError).
    public int ReportOrStdout(string workspaceFullPath, bool workspaceWritable, string? baseRef, string toolVersion, ProfileProblem problem)
    {
        return workspaceWritable
            ? WriteErrorReport(workspaceFullPath, baseRef, baseSha: null, toolVersion, [problem])
            : WriteUnsafeWorkspaceError(baseRef, toolVersion, problem);
    }

    // Writes the error report (R-005 shape) and returns its exit code. Shared
    // by `ProfileCheck` and the `ProfileBuild` step, whose short-circuits
    // (SY-MANIFEST / SY-PACKAGES / SY-TRUST, the SY-NOTBUILT load failure)
    // write through it.
    public int WriteErrorReport(string workspaceFullPath, string? baseRef, string? baseSha, string toolVersion, IReadOnlyList<ProfileProblem> problems)
        => WriteReport(workspaceFullPath, ProfileReports.Error(baseRef, baseSha, toolVersion, CreatedUtc(), problems, tool: reportTool));

    // R-001 / R-004: the workspace is not known to be safe to write a report
    // into (it could be inside a work tree that is not yet known to be
    // outside the repository, or the probe itself failed), so the normal
    // reports/* write is skipped. The Markdown the written report would
    // carry goes to stdout, the problem to stderr, no file is created, and
    // the process exits 2. Same shape as WriteReport's stdout line, minus
    // the `report: <path>` line, so a caller parsing the output can tell
    // the report was not persisted. Takes a ProfileProblem (not just a
    // string) so the SY-GIT / SY-TRUST / SY-WORKSPACE / SY-INTERNAL codes
    // reach stderr the same way they would in the written report.
    private int WriteUnsafeWorkspaceError(string? baseRef, string toolVersion, ProfileProblem problem)
    {
        ProfileReport report = ProfileReports.Error(baseRef, baseSha: null, toolVersion, CreatedUtc(), [problem], tool: reportTool);
        string markdown = WorkspaceReportWriter.RenderMarkdown(report, tool);
        Console.Error.WriteLine($"{tool.Name}: {problem.Id}: {problem.Message}");
        Console.Write(markdown);
        return CheckExitCodes.ToolFailure;
    }

    // The contract of R-005: the Markdown goes to stdout, the report path
    // after it, and the exit code is the report's. A report is not written
    // into the workspace when the spelling may reach a planted folder now:
    // the workspace no longer is the directory the run's first sandbox
    // plan pinned (WorkspacePinRecord, decided from the outcome, whatever
    // the report says, #1447 review m-C), or the report carries a sandbox
    // refusal of the workspace itself (WithholdsFromWorkspace).
    public int WriteReport(string workspaceFullPath, ProfileReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        string markdown = WorkspaceReportWriter.RenderMarkdown(report, tool);
        if (WithholdsFromWorkspace(report) || !WorkspacePinRecord.StillPinned(workspaceFullPath))
        {
            foreach (ProfileProblem problem in report.Problems)
            {
                Console.Error.WriteLine($"{tool.Name}: {problem.Id}: {problem.Message}");
            }

            Console.Write(markdown);
            return report.ExitCode;
        }

        string jsonPath = WorkspaceReportWriter.Write(workspaceFullPath, report, markdown, tool);
        Console.Write(markdown);
        Console.WriteLine($"report: {jsonPath}");
        return report.ExitCode;
    }

    // #1447 (m3): whether a report carries a SY-SANDBOX refusal of the
    // profile workspace (ProfileWorkspaceBind's and its pin's refusals all
    // name it): a pin mismatch means the spelling may now reach a planted
    // folder, so the report goes to stdout and its problems to stderr, the
    // unsafe-workspace shape (WriteUnsafeWorkspaceError), and no file is
    // written into the workspace.
    public static bool WithholdsFromWorkspace(ProfileReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.Problems.Any(problem => problem.Id is "SY-SANDBOX"
            && problem.Message.Contains(ProfileWorkspaceBind.What + " ", StringComparison.Ordinal));
    }

    public static string CreatedUtc() => DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);

    // The shared read-or-fail seam (case 0006 R-080; #525): a workspace file
    // read before the build whose failure is a SY-WORKSPACE error report.
    // The gate does not see the verdict types, so the body is generic: a
    // caller passes the type-specific TryReadWorkspace, and on a successful
    // read it returns the entries with a null failure code; on failure it
    // writes the SY-WORKSPACE error report (so lint and arch keep their own
    // JSON shape through their own writer) and returns an empty list with
    // the report's exit code.
    public IReadOnlyList<T> ReadOrFail<T>(string workspaceFullPath, string baseRef, string toolVersion, WorkspaceTryRead<T> tryRead, out int? failureExitCode)
    {
        if (tryRead(workspaceFullPath, out IReadOnlyList<T> items, out string? error))
        {
            failureExitCode = null;
            return items;
        }

        failureExitCode = WriteErrorReport(workspaceFullPath, baseRef, baseSha: null, toolVersion,
            [new ProfileProblem("SY-WORKSPACE", error ?? string.Empty)]);
        return [];
    }
}
