using System.Text.Json.Nodes;
using Sy11a.Gate.Workspace;

namespace Sy11a.Gate.Tests;

[Collection(ConsoleCollection.Name)]
public sealed class WorkspaceErrorReportTests : IDisposable
{
    private readonly ArchReportWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task WriteErrorReport_WritesTheJsonAndMarkdownPairUnderReportsAndReturnsTwoAsync()
    {
        WorkspaceErrorReport errorReport = ArchReportWorkspace.ErrorReport();

        ConsoleRun run = await ConsoleRedirect.RunAsync(
            () => Task.FromResult(errorReport.WriteErrorReport(_workspace.Path, "base", "0123456789abcdef", "1.2.3", [new ProfileProblem("SY-GIT", "no base")])));

        Assert.Equal(CheckExitCodes.ToolFailure, run.ExitCode);
        Assert.True(File.Exists(Path.ChangeExtension(_workspace.SingleReportPath(), ".md")));
        JsonObject report = await _workspace.ReadSingleReportAsync();
        Assert.Equal("error", (string?)report["status"]);
        Assert.Equal(2, (int?)report["exitCode"]);
        Assert.Equal("base", (string?)report["baseRef"]);
        Assert.Equal("0123456789abcdef", (string?)report["baseSha"]);
        Assert.Equal("1.2.3", (string?)report["toolVersion"]);
        ArchReportWorkspace.AssertSingleProblem(report, "SY-GIT", "no base");
        Assert.Contains("- SY-GIT: no base", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteErrorReport_WithoutAReportTool_LeavesTheToolFieldOutAsync()
    {
        JsonObject report = await WriteGitErrorReportAsync(reportTool: null);

        Assert.False(report.ContainsKey("tool"));
    }

    [Fact]
    public async Task WriteErrorReport_WithAReportTool_WritesItAsTheToolFieldAsync()
    {
        JsonObject report = await WriteGitErrorReportAsync("sy11a-arch");

        Assert.Equal("sy11a-arch", (string?)report["tool"]);
    }

    [Fact]
    public async Task ReportOrStdout_WorkspaceNotWritable_WritesNoFileAndPrintsTheProblemAndTheMarkdownAsync()
    {
        WorkspaceErrorReport errorReport = ArchReportWorkspace.ErrorReport();

        ConsoleRun run = await ConsoleRedirect.RunAsync(
            () => Task.FromResult(errorReport.ReportOrStdout(_workspace.Path, workspaceWritable: false, "base", "1.2.3", new ProfileProblem("SY-TRUST", "not trusted"))));

        Assert.Equal(CheckExitCodes.ToolFailure, run.ExitCode);
        Assert.False(Directory.Exists(_workspace.Reports));
        Assert.Empty(Directory.GetFileSystemEntries(_workspace.Path));
        Assert.Equal("sy11a-arch: SY-TRUST: not trusted" + Environment.NewLine, run.Error);

        // Exactly the Markdown the written report would carry: the status line, the problem, and no `report:` line after it.
        ProfileReport unwritten = ProfileReports.Error("base", baseSha: null, "1.2.3", "2026-10-15T00:00:00.0000000Z", [new ProfileProblem("SY-TRUST", "not trusted")], tool: "sy11a-arch");
        Assert.Equal(WorkspaceReportWriter.RenderMarkdown(unwritten, ArchReportWorkspace.Tool), run.Output);
        Assert.StartsWith("sy11a-arch: error vs base", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportOrStdout_WorkspaceWritable_WritesTheReportAsync()
    {
        WorkspaceErrorReport errorReport = ArchReportWorkspace.ErrorReport();

        ConsoleRun run = await ConsoleRedirect.RunAsync(
            () => Task.FromResult(errorReport.ReportOrStdout(_workspace.Path, workspaceWritable: true, "base", "1.2.3", new ProfileProblem("SY-TRUST", "not trusted"))));

        Assert.Equal(CheckExitCodes.ToolFailure, run.ExitCode);
        JsonObject report = await _workspace.ReadSingleReportAsync();
        Assert.Equal("SY-TRUST", (string?)report["problems"]![0]!["id"]);
        Assert.Empty(run.Error);
    }

    [Theory]
    [InlineData(0, "clean")]
    [InlineData(1, "failing")]
    public async Task WriteReport_ReturnsTheReportsExitCodeAndPrintsTheReportPathAsync(int exitCode, string status)
    {
        WorkspaceErrorReport errorReport = ArchReportWorkspace.ErrorReport();
        ProfileReport report = new(1, status, exitCode, "base", "0123456789abcdef", 1, "1.2.3", "2026-10-15T00:00:00.0000000Z", [], [], [], [], 0);

        ConsoleRun run = await ConsoleRedirect.RunAsync(() => Task.FromResult(errorReport.WriteReport(_workspace.Path, report)));

        Assert.Equal(exitCode, run.ExitCode);
        string jsonPath = _workspace.SingleReportPath();
        string markdown = await File.ReadAllTextAsync(Path.ChangeExtension(jsonPath, ".md"), TestContext.Current.CancellationToken);
        Assert.Equal(markdown + "report: " + jsonPath + Environment.NewLine, run.Output);
    }

    // #1447 (m3): a report is withheld from the workspace only when it carries a SY-SANDBOX refusal that names the profile
    // workspace (ProfileWorkspaceBind's refusals and its pin's): another sandbox refusal, the workspace named under another id,
    // and a report without problems are written as before.
    [Theory]
    [InlineData("SY-SANDBOX", "the profile workspace /srv/ws lies under /srv, a folder the gate's account can write", true)]
    [InlineData("SY-SANDBOX", "the repository /srv/repo resolves to /data/repo, not to its own spelling", false)]
    [InlineData("SY-GIT", "the profile workspace /srv/ws has no base", false)]
    [InlineData("", "", false)]
    public void WithholdsFromWorkspace_OnlyForASandboxRefusalOfTheWorkspace(string id, string message, bool withheld)
    {
        ProfileProblem[] problems = id.Length is 0 ? [] : [new ProfileProblem("SY-GIT", "no base"), new ProfileProblem(id, message)];

        bool answer = WorkspaceErrorReport.WithholdsFromWorkspace(ProfileReports.Error("base", baseSha: null, "1.2.3", "2026-10-15T00:00:00.0000000Z", problems, tool: "sy11a-arch"));

        Assert.Equal(withheld, answer);
    }

    // #1447 (m3): a report with a workspace refusal writes nothing into the workspace - no reports/ folder - since its spelling
    // may reach a planted folder now; its problems go to stderr, the Markdown to stdout with no `report:` line, and the exit code
    // is the report's.
    [Fact]
    public async Task WriteReport_WithAWorkspaceRefusal_WritesNothingIntoTheWorkspaceAsync()
    {
        WorkspaceErrorReport errorReport = ArchReportWorkspace.ErrorReport();
        string refusal = $"{ProfileWorkspaceBind.What} {_workspace.Path} changed while the sandbox ran";
        ProfileReport report = ProfileReports.Error("base", baseSha: null, "1.2.3", "2026-10-15T00:00:00.0000000Z", [new ProfileProblem("SY-SANDBOX", refusal)], tool: "sy11a-arch");

        ConsoleRun run = await ConsoleRedirect.RunAsync(() => Task.FromResult(errorReport.WriteReport(_workspace.Path, report)));

        Assert.Equal(report.ExitCode, run.ExitCode);
        Assert.False(Directory.Exists(_workspace.Reports), "the withheld report created the reports folder");
        Assert.Empty(Directory.GetFileSystemEntries(_workspace.Path));
        Assert.Equal($"sy11a-arch: SY-SANDBOX: {refusal}" + Environment.NewLine, run.Error);
        Assert.Equal(WorkspaceReportWriter.RenderMarkdown(report, ArchReportWorkspace.Tool), run.Output);
    }

    // #1447 (m-C): the run's first sandbox plan pins the workspace (ProfileWorkspaceBind.Close records the pin, here for this
    // row's own fixture folder, so the process-wide record is not shared). A workspace moved away and replanted at its spelling
    // afterwards is no longer the pinned folder: a clean report goes to stdout only, and nothing is written into the planted
    // one. The control, with no move, writes the report as before.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WriteReport_AfterThePlanPinnedTheWorkspace_WritesOnlyWhileItIsThePinnedFolderAsync(bool replanted)
    {
        string workspace = _workspace.Path;
        string moved = PinWorkspace(replanted);
        try
        {
            WorkspaceErrorReport errorReport = ArchReportWorkspace.ErrorReport();
            ProfileReport report = new(1, "clean", 0, "base", "0123456789abcdef", 1, "1.2.3", "2026-10-15T00:00:00.0000000Z", [], [], [], [], 0);

            ConsoleRun run = await ConsoleRedirect.RunAsync(() => Task.FromResult(errorReport.WriteReport(workspace, report)));

            Assert.Equal(0, run.ExitCode);
            Assert.Equal(!replanted, WorkspacePinRecord.StillPinned(workspace));
            Assert.Equal(!replanted, Directory.Exists(_workspace.Reports));
            string markdown = WorkspaceReportWriter.RenderMarkdown(report, ArchReportWorkspace.Tool);
            if (!replanted)
            {
                Assert.Null(WorkspacePinRecord.MovedRefusal(workspace));
                Assert.Equal(markdown + "report: " + _workspace.SingleReportPath() + Environment.NewLine, run.Output);
                return;
            }

            string refusal = Assert.IsType<string>(WorkspacePinRecord.MovedRefusal(workspace));
            Assert.Contains(workspace, refusal, StringComparison.Ordinal);
            Assert.Contains("before the gate writes into it", refusal, StringComparison.Ordinal);
            Assert.Equal(markdown, run.Output);
        }
        finally
        {
            DeleteIfPresent(moved);
        }
    }

    // #1447: the report writer itself re-checks the pin before it writes: a workspace replanted after the plan pinned it is
    // refused (SY-SANDBOX) with the pin's own refusal, and nothing is written into the planted folder.
    [Fact]
    public void WorkspaceReportWriter_IntoAWorkspaceReplantedAfterThePlan_RefusesAndWritesNothing()
    {
        string moved = PinWorkspace(replanted: true);
        try
        {
            ProfileReport report = new(1, "clean", 0, "base", "0123456789abcdef", 1, "1.2.3", "2026-10-15T00:00:00.0000000Z", [], [], [], [], 0);

            BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => WorkspaceReportWriter.Write(_workspace.Path, report, "md", ArchReportWorkspace.Tool));

            Assert.Contains(_workspace.Path, refusal.Message, StringComparison.Ordinal);
            Assert.Contains("before the gate writes into it", refusal.Message, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFileSystemEntries(_workspace.Path));
        }
        finally
        {
            DeleteIfPresent(moved);
        }
    }

    // Plans this row's workspace through ProfileWorkspaceBind.Close, which records its pin (the record is process-wide; each row
    // has its own fixture folder), and, when `replanted`, moves it away and makes a new folder at its spelling; answers where
    // the pinned folder went.
    private string PinWorkspace(bool replanted)
    {
        string workspace = _workspace.Path;
        Assert.SkipUnless(string.Equals(PathHelper.ResolveFinal(workspace), workspace, StringComparison.Ordinal), $"{workspace} is reached through a link on this host");
        _ = ProfileWorkspaceBind.Close(workspace, Path.GetDirectoryName(workspace), [], "the test sandbox");
        string moved = workspace + "-moved";
        if (replanted)
        {
            Directory.Move(workspace, moved);
            _ = Directory.CreateDirectory(workspace);
        }

        return moved;
    }

    private static void DeleteIfPresent(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public void CreatedUtc_IsARoundTripUtcStamp()
    {
        string created = WorkspaceErrorReport.CreatedUtc();

        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{7}Z$", created);
    }

    [Fact]
    public void ReadOrFail_TheReadSucceeds_ReturnsTheItemsAndNoFailureCodeWithoutAReport()
    {
        // The read hands back the path it was given, so the test sees that ReadOrFail forwards the workspace.
        IReadOnlyList<string> items = ArchReportWorkspace.ErrorReport().ReadOrFail(
            _workspace.Path,
            "base",
            "1.2.3",
            static (string workspaceFullPath, out IReadOnlyList<string> read, out string? error) =>
            {
                read = [workspaceFullPath];
                error = null;
                return true;
            },
            out int? failureExitCode);

        string[] expected = [_workspace.Path];
        Assert.Equal(expected, items);
        Assert.Null(failureExitCode);
        Assert.False(Directory.Exists(_workspace.Reports));
    }

    [Fact]
    public async Task ReadOrFail_TheReadFails_WritesAnSyWorkspaceReportWithTheErrorAndReturnsNothingAsync()
    {
        IReadOnlyList<string>? items = null;
        int? failureExitCode = null;

        _ = await ConsoleRedirect.RunAsync(() =>
        {
            // The read fails; the item it leaves behind must not reach the caller.
            items = ArchReportWorkspace.ErrorReport().ReadOrFail(
                _workspace.Path,
                "base",
                "1.2.3",
                static (string workspaceFullPath, out IReadOnlyList<string> read, out string? error) =>
                {
                    read = ["left behind"];
                    error = workspaceFullPath + ": unreadable";
                    return false;
                },
                out failureExitCode);
            return Task.FromResult(0);
        });

        Assert.Equal<int?>(CheckExitCodes.ToolFailure, failureExitCode);
        Assert.NotNull(items);
        Assert.Empty(items);
        JsonObject report = await _workspace.ReadSingleReportAsync();
        Assert.Equal("base", (string?)report["baseRef"]);
        ArchReportWorkspace.AssertSingleProblem(report, "SY-WORKSPACE", _workspace.Path + ": unreadable");
    }

    // Writes an SY-GIT error report through a writer built with this reportTool and reads the report back.
    private async Task<JsonObject> WriteGitErrorReportAsync(string? reportTool)
    {
        WorkspaceErrorReport errorReport = ArchReportWorkspace.ErrorReport(reportTool);
        _ = await ConsoleRedirect.RunAsync(
            () => Task.FromResult(errorReport.WriteErrorReport(_workspace.Path, "base", baseSha: null, "1.2.3", [new ProfileProblem("SY-GIT", "no base")])));
        return await _workspace.ReadSingleReportAsync();
    }
}
