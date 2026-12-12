using Sy11a.Gate;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;
using static Sy11a.Lint.SmallTests.ProfileReportInputs;

namespace Sy11a.Lint.SmallTests;

// #469: the profile report states the build's sandbox (decision 0009) the way the check report does, and a profile run
// on a platform without the sandbox carries the SY-SANDBOX note, which never changes the status or the exit code.
public sealed class ProfileReportSandboxTests
{
    private const string UnsandboxedLine = "none (platform)";

    private static readonly Finding _note = new(
        "SY-SANDBOX", "note", "the build ran unsandboxed on this platform", string.Empty, 0, 0, 0, 0, [], []);

    [Fact]
    public void ASandboxedRun_CarriesTheSandboxLine_AndNoNote()
    {
        ProfileReport profile = Build(Run("bwrap"), []);

        Assert.Equal("bwrap", profile.Sandbox);
        Assert.Null(profile.Notes);
        AssertClean(profile);
    }

    [Fact]
    public void AnUnsandboxedRun_CarriesTheLineAndTheNote_AndStaysClean()
    {
        ProfileReport profile = Build(Run(UnsandboxedLine), [_note]);

        Assert.Equal(UnsandboxedLine, profile.Sandbox);
        ProfileProblem note = Assert.Single(profile.Notes!);
        Assert.Equal(("SY-SANDBOX", _note.Message), (note.Id, note.Message));
        Assert.Empty(profile.Failing);
        Assert.Empty(profile.Nearby);
        Assert.Equal(0, profile.UnchangedFileFindings);
        AssertClean(profile);
    }

    [Fact]
    public void ARunWithoutARunInfo_HasNeitherTheLineNorTheNote()
    {
        ProfileReport profile = ProfileReportBuilder.Build(CheckOf([]), WholeFile("App/x.cs"), "/repo", "0.0.0", "2026-01-01T00:00:00Z");

        Assert.Null(profile.Sandbox);
        Assert.Null(profile.Notes);
    }

    // Only the built-in note is a note: the same id at another level, or with a path, is a finding like any other.
    [Fact]
    public void AnSySandboxFindingThatIsNotTheBuiltInNote_IsNotTurnedIntoANote()
    {
        Finding loud = _note with { Level = "error" };
        Finding located = _note with { Path = "App/x.cs", StartLine = 3, EndLine = 3 };

        ProfileReport profile = Build(Run(UnsandboxedLine), [loud, located]);

        Assert.Null(profile.Notes);
        Assert.Contains(profile.Failing, static f => f.RuleId is "SY-SANDBOX" && f.Path is "App/x.cs");
    }

    [Fact]
    public void TheMarkdown_PrintsTheSandboxLineAfterTheStatusLine_AndTheNotesAtTheEnd()
    {
        ProfileReport profile = Build(Run(UnsandboxedLine), [_note]);

        string markdown = ProfileReportWriter.RenderMarkdown(profile).Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.StartsWith("sy11a-lint: clean", markdown, StringComparison.Ordinal);
        Assert.Contains(": 0 failing, 0 nearby, 0 unchanged-file findings\nsandbox: none (platform)\n", markdown, StringComparison.Ordinal);
        Assert.EndsWith("\n## Notes\n- SY-SANDBOX: " + _note.Message + "\n", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMarkdownOfAReportWithoutASandbox_HasNoSandboxLineAndNoNotes()
    {
        ProfileReport profile = ProfileReportBuilder.Build(CheckOf([]), WholeFile("App/x.cs"), "/repo", "0.0.0", "2026-01-01T00:00:00Z");

        string markdown = ProfileReportWriter.RenderMarkdown(profile);

        Assert.DoesNotContain("sandbox:", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("## Notes", markdown, StringComparison.Ordinal);
    }

    private static CheckRunInfo Run(string sandbox)
        => new(Mode: "full", BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: null, Sandbox: sandbox);

    private static ProfileReport Build(CheckRunInfo run, Finding[] findings)
    {
        CheckReport report = new(CheckStatus.Clean, 0, [], findings, [], [], run);
        return ProfileReportBuilder.Build(report, WholeFile("App/x.cs"), "/repo", "0.0.0", "2026-01-01T00:00:00Z");
    }
}
