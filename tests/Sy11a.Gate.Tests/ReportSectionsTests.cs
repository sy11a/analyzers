using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The optional additions of the shared report (finding details and the settings, not-checked and advisory lists):
/// the SARIF properties and the Markdown lines they write, and what is absent when they are null or empty.
/// </summary>
public sealed class ReportSectionsTests
{
    private const string Root = "/repo";

    private static Finding SubjectFinding(int line, FindingDetails? details) =>
        new("SYG0001", "error", "message of the subject finding", string.Empty, line, 0, 0, 0, [], [], details);

    private static Finding FileFinding(FindingDetails? details) => FindingAt("src/A.cs", 2, details);

    private static Finding FindingAt(string path, int line, FindingDetails? details = null) =>
        new("SYG0002", "error", "message of the file finding", path, line, 1, line, 5, ["App"], ["net10.0"], details);

    private static CheckReport ReportOf(IReadOnlyList<Finding> findings, CheckReportSections? sections = null) =>
        new(CheckStatus.Findings, ExitCode: 1, Rules: [], Findings: findings, Problems: [], SourceLogs: [], Run: null, Sections: sections);

    private static JsonNode Sarif(CheckReport report)
    {
        using MemoryStream stream = new();
        SarifReportWriter.Write(report, Root, "1.2.3", stream);
        stream.Position = 0;
        return JsonNode.Parse(stream)!;
    }

    private static JsonObject InvocationProperties(JsonNode sarif) => sarif["runs"]![0]!["invocations"]![0]!["properties"]!.AsObject();

    private static JsonNode FirstResult(JsonNode sarif) => sarif["runs"]![0]!["results"]![0]!;

    private static JsonObject ResultProperties(JsonNode sarif) => FirstResult(sarif)["properties"]!.AsObject();

    private static string[] Keys(IEnumerable<KeyValuePair<string, JsonNode?>> properties) => [.. properties.Select(p => p.Key)];

    private static int IndexOf(string[] lines, string value) => Array.FindIndex(lines, line => string.Equals(line, value, StringComparison.Ordinal));

    private static string[] Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static string Markdown(CheckReport report, string? root = null) => MarkdownReport.Render(report, root ?? Root);

    // ---- SARIF: finding details

    [Fact]
    public void Sarif_FindingWithoutDetails_HasNoDetailProperties()
    {
        JsonObject properties = ResultProperties(Sarif(ReportOf([FileFinding(details: null)])));

        Assert.Equal(["sy11a.projects", "sy11a.targetFrameworks"], Keys(properties));
    }

    [Fact]
    public void Sarif_EmptyDetails_AddsNoProperty()
    {
        JsonObject properties = ResultProperties(Sarif(ReportOf([FileFinding(new FindingDetails(Subject: null, FixSafety: null, FixCommand: null, FixSharedRef: null))])));

        Assert.Equal(["sy11a.projects", "sy11a.targetFrameworks"], Keys(properties));
    }

    [Fact]
    public void Sarif_AllDetailFields_AreWrittenAfterTheExistingProperties()
    {
        FindingDetails details = new("title", "safe", "git commit --amend", FixSharedRef: true);

        JsonObject properties = ResultProperties(Sarif(ReportOf([SubjectFinding(line: 4, details)])));

        Assert.Equal(
            ["sy11a.projects", "sy11a.targetFrameworks", "sy11a.subject", "sy11a.subjectLine", "sy11a.fix.safety", "sy11a.fix.command", "sy11a.fix.sharedRef"],
            Keys(properties));
        Assert.Equal("title", (string?)properties["sy11a.subject"]);
        Assert.Equal(4, (int?)properties["sy11a.subjectLine"]);
        Assert.Equal("safe", (string?)properties["sy11a.fix.safety"]);
        Assert.Equal("git commit --amend", (string?)properties["sy11a.fix.command"]);
        Assert.True((bool?)properties["sy11a.fix.sharedRef"]);
    }

    [Fact]
    public void Sarif_SubjectOnly_WritesTheSubjectAndTheLineButNoFixProperty()
    {
        JsonObject properties = ResultProperties(Sarif(ReportOf([SubjectFinding(line: 2, new FindingDetails(Subject: "body", FixSafety: null, FixCommand: null, FixSharedRef: null))])));

        Assert.Equal("body", (string?)properties["sy11a.subject"]);
        Assert.Equal(2, (int?)properties["sy11a.subjectLine"]);
        Assert.False(properties.ContainsKey("sy11a.fix.safety"));
        Assert.False(properties.ContainsKey("sy11a.fix.command"));
        Assert.False(properties.ContainsKey("sy11a.fix.sharedRef"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Sarif_SubjectWithoutAPositiveLine_WritesNoSubjectLine(int line)
    {
        JsonObject properties = ResultProperties(Sarif(ReportOf([SubjectFinding(line, new FindingDetails(Subject: "branch", FixSafety: null, FixCommand: null, FixSharedRef: null))])));

        Assert.Equal("branch", (string?)properties["sy11a.subject"]);
        Assert.False(properties.ContainsKey("sy11a.subjectLine"));
    }

    [Fact]
    public void Sarif_FixWithoutASubject_WritesNoSubjectAndNoSubjectLine()
    {
        JsonObject properties = ResultProperties(Sarif(ReportOf([FileFinding(new FindingDetails(Subject: null, FixSafety: "review", FixCommand: "do the thing", FixSharedRef: false))])));

        Assert.False(properties.ContainsKey("sy11a.subject"));
        Assert.False(properties.ContainsKey("sy11a.subjectLine"));
        Assert.Equal("review", (string?)properties["sy11a.fix.safety"]);
        Assert.Equal("do the thing", (string?)properties["sy11a.fix.command"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Sarif_SharedRef_IsWrittenForBothValues(bool shared)
    {
        JsonObject properties = ResultProperties(Sarif(ReportOf([FileFinding(new FindingDetails(Subject: null, FixSafety: null, FixCommand: null, FixSharedRef: shared))])));

        Assert.Equal(shared, (bool?)properties["sy11a.fix.sharedRef"]);
    }

    [Fact]
    public void Sarif_SubjectFinding_HasNoLocations()
    {
        JsonNode result = FirstResult(Sarif(ReportOf([SubjectFinding(line: 3, new FindingDetails(Subject: "title", FixSafety: null, FixCommand: null, FixSharedRef: null))])));

        Assert.Null(result["locations"]);
    }

    [Fact]
    public void Sarif_FileFindingWithDetails_KeepsItsLocation()
    {
        JsonNode result = FirstResult(Sarif(ReportOf([FileFinding(new FindingDetails(Subject: null, FixSafety: "safe", FixCommand: "fix it", FixSharedRef: null))])));

        Assert.Equal("src/A.cs", (string?)result["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"]);
        Assert.Equal(2, (int?)result["locations"]![0]!["physicalLocation"]!["region"]!["startLine"]);
    }

    // ---- SARIF: the three lists

    [Fact]
    public void Sarif_WithoutSections_HasNoneOfTheThreeListProperties()
    {
        JsonObject properties = InvocationProperties(Sarif(ReportOf([])));

        Assert.False(properties.ContainsKey("sy11a.settings"));
        Assert.False(properties.ContainsKey("sy11a.notChecked"));
        Assert.False(properties.ContainsKey("sy11a.advisory"));
    }

    [Fact]
    public void Sarif_SectionsWithAllListsNull_HasNoneOfTheThreeListProperties()
    {
        JsonObject properties = InvocationProperties(Sarif(ReportOf([], new CheckReportSections(Settings: null, NotChecked: null, Advisory: null))));

        Assert.False(properties.ContainsKey("sy11a.settings"));
        Assert.False(properties.ContainsKey("sy11a.notChecked"));
        Assert.False(properties.ContainsKey("sy11a.advisory"));
    }

    [Fact]
    public void Sarif_EmptyLists_WriteEmptyArrays()
    {
        JsonObject properties = InvocationProperties(Sarif(ReportOf([], new CheckReportSections(Settings: [], NotChecked: [], Advisory: []))));

        Assert.Empty(properties["sy11a.settings"]!.AsArray());
        Assert.Empty(properties["sy11a.notChecked"]!.AsArray());
        Assert.Empty(properties["sy11a.advisory"]!.AsArray());
    }

    [Fact]
    public void Sarif_ListsFollowTheExistingInvocationPropertiesInOrder()
    {
        CheckRunInfo run = new("full", BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: 1.5);
        CheckReport report = ReportOf([], new CheckReportSections(Settings: [], NotChecked: [], Advisory: [])) with { Run = run };

        string[] keys = Keys(InvocationProperties(Sarif(report)));

        Assert.Equal(
            ["sy11a.status", "sy11a.exitCode", "sy11a.mode", "sy11a.sourceLogs", "sy11a.buildSeconds", "sy11a.settings", "sy11a.notChecked", "sy11a.advisory"],
            keys);
    }

    [Fact]
    public void Sarif_Settings_WriteKeyDefaultValueAndTheCeilingWhenThereIsOne()
    {
        CheckReportSections sections = new(
            [
                new ReportSetting(Key: "maxLocations", Default: "5", Value: "9", Ceiling: "20", HeaderLine: "maxLocations 9"),
                new ReportSetting(Key: "style", Default: "strict", Value: "lenient", Ceiling: null, HeaderLine: "style lenient"),
            ],
            NotChecked: null,
            Advisory: null);

        JsonArray settings = InvocationProperties(Sarif(ReportOf([], sections)))["sy11a.settings"]!.AsArray();

        Assert.Equal(2, settings.Count);
        Assert.Equal(["key", "default", "value", "ceiling"], Keys(settings[0]!.AsObject()));
        Assert.Equal("maxLocations", (string?)settings[0]!["key"]);
        Assert.Equal("5", (string?)settings[0]!["default"]);
        Assert.Equal("9", (string?)settings[0]!["value"]);
        Assert.Equal("20", (string?)settings[0]!["ceiling"]);
        Assert.Equal(["key", "default", "value"], Keys(settings[1]!.AsObject()));
        Assert.DoesNotContain("style lenient", settings.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Sarif_Settings_ComeBeforeNotChecked()
    {
        CheckReportSections sections = new(Settings: [new ReportSetting(Key: "k", Default: "a", Value: "b", Ceiling: null, HeaderLine: "h")], NotChecked: [new NotCheckedRule(RuleId: "SYG0100", Reason: "r")], Advisory: null);

        string[] keys = Keys(InvocationProperties(Sarif(ReportOf([], sections))));

        Assert.True(IndexOf(keys, "sy11a.settings") < IndexOf(keys, "sy11a.notChecked"));
    }

    [Fact]
    public void Sarif_NotChecked_WritesRuleIdAndReason()
    {
        CheckReportSections sections = new(Settings: null, NotChecked: [new NotCheckedRule(RuleId: "SYG0101", Reason: "no network"), new NotCheckedRule(RuleId: "SYG0102", Reason: "no remote")], Advisory: null);

        JsonArray rows = InvocationProperties(Sarif(ReportOf([], sections)))["sy11a.notChecked"]!.AsArray();

        Assert.Equal(2, rows.Count);
        Assert.Equal(["ruleId", "reason"], Keys(rows[0]!.AsObject()));
        Assert.Equal("SYG0101", (string?)rows[0]!["ruleId"]);
        Assert.Equal("no network", (string?)rows[0]!["reason"]);
        Assert.Equal("SYG0102", (string?)rows[1]!["ruleId"]);
    }

    [Fact]
    public void Sarif_Advisory_WritesAllFieldsWhenAllAreSet()
    {
        CheckReportSections sections = new(Settings: null, NotChecked: null, Advisory: [new AdvisorySignal(Kind: "long-title", Path: "src/A.cs", Line: 7, Message: "the title is long", Detail: "72 of 50")]);

        JsonNode row = InvocationProperties(Sarif(ReportOf([], sections)))["sy11a.advisory"]![0]!;

        Assert.Equal(["kind", "path", "line", "message", "detail"], Keys(row.AsObject()));
        Assert.Equal("long-title", (string?)row["kind"]);
        Assert.Equal("src/A.cs", (string?)row["path"]);
        Assert.Equal(7, (int?)row["line"]);
        Assert.Equal("the title is long", (string?)row["message"]);
        Assert.Equal("72 of 50", (string?)row["detail"]);
    }

    [Fact]
    public void Sarif_Advisory_LeavesOutPathAndDetailWhenNull()
    {
        CheckReportSections sections = new(Settings: null, NotChecked: null, Advisory: [new AdvisorySignal(Kind: "k", Path: null, Line: 0, Message: "m", Detail: null)]);

        JsonNode row = InvocationProperties(Sarif(ReportOf([], sections)))["sy11a.advisory"]![0]!;

        Assert.Equal(["kind", "message"], Keys(row.AsObject()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Sarif_Advisory_LeavesOutALineThatIsNotPositive(int line)
    {
        CheckReportSections sections = new(Settings: null, NotChecked: null, Advisory: [new AdvisorySignal(Kind: "k", Path: "src/A.cs", Line: line, Message: "m", Detail: null)]);

        JsonNode row = InvocationProperties(Sarif(ReportOf([], sections)))["sy11a.advisory"]![0]!;

        Assert.Null(row["line"]);
        Assert.Equal("src/A.cs", (string?)row["path"]);
    }

    // ---- Markdown: finding details

    private static FindingDetails DetailsOf(string? subject = null, string? safety = null, string? command = null, bool? sharedRef = null) =>
        new(Subject: subject, FixSafety: safety, FixCommand: command, FixSharedRef: sharedRef);

    private static string[] SubjectLines(int line, FindingDetails details) => Lines(Markdown(ReportOf([SubjectFinding(line, details)])));

    // The lines that follow the first line equal to the given one, one after the other.
    private static void AssertFollowedBy(string[] lines, string line, params string[] following)
    {
        int at = IndexOf(lines, line);
        Assert.True(at >= 0);
        Assert.Equal(following, lines[(at + 1)..(at + 1 + following.Length)]);
    }

    // A section: an empty line, the heading, then the given lines.
    private static void AssertSection(string[] lines, string heading, params string[] following)
    {
        int at = IndexOf(lines, heading);
        Assert.True(at >= 1);
        Assert.Equal(string.Empty, lines[at - 1]);
        AssertFollowedBy(lines, heading, following);
    }

    [Theory]
    [InlineData(3, "commit:abc1234", "- `commit:abc1234`:3: message of the subject finding")]
    [InlineData(0, "branch", "- `branch`: message of the subject finding")]
    [InlineData(3, null, "- message of the subject finding")]
    public void Markdown_SubjectFinding_PrintsTheSubjectWithItsLineIfAnyAndTheMessage(int line, string? subject, string expected)
        => Assert.Contains(expected, SubjectLines(line, DetailsOf(subject)), StringComparer.Ordinal);

    [Fact]
    public void Markdown_SubjectFindingWithAFix_PrintsTheFixLineRightAfterIt()
        => AssertFollowedBy(SubjectLines(1, DetailsOf("title", "safe", "git commit --amend")), "- `title`:1: message of the subject finding", "  fix (safe): `git commit --amend`");

    [Fact]
    public void Markdown_ProjectFindingWithAFix_PrintsTheFixLineRightAfterIt()
    {
        Finding finding = new("SYG0003", "error", "message of the project finding", string.Empty, 0, 0, 0, 0, ["App"], [], DetailsOf(safety: "safe", command: "dotnet format"));

        AssertFollowedBy(Lines(Markdown(ReportOf([finding]))), "- `App` (project): message of the project finding", "  fix (safe): `dotnet format`");
    }

    [Fact]
    public void Markdown_PathlessFindingWithoutASubjectWithAFix_PrintsTheFixLineRightAfterIt()
        => AssertFollowedBy(SubjectLines(3, DetailsOf(safety: "safe", command: "git rebase")), "- message of the subject finding", "  fix (safe): `git rebase`");

    [Fact]
    public void Markdown_FixWithSharedRef_AddsTheSharedNote()
        => Assert.Contains("  fix (review): `git rebase` (touches what is already shared)", SubjectLines(1, DetailsOf("title", "review", "git rebase", sharedRef: true)), StringComparer.Ordinal);

    [Fact]
    public void Markdown_FixWithSharedRefFalse_AddsNoSharedNote()
    {
        string text = Markdown(ReportOf([SubjectFinding(line: 1, DetailsOf("title", "safe", "git rebase", sharedRef: false))]));

        Assert.Contains("  fix (safe): `git rebase`", Lines(text), StringComparer.Ordinal);
        Assert.DoesNotContain("touches what is already shared", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_FixWithoutASafety_PrintsUnrated()
        => Assert.Contains("  fix (unrated): `git rebase`", SubjectLines(1, DetailsOf("title", command: "git rebase")), StringComparer.Ordinal);

    [Fact]
    public void Markdown_DetailsWithoutAFixCommand_PrintNoFixLine()
        => Assert.DoesNotContain("fix (", Markdown(ReportOf([SubjectFinding(line: 1, DetailsOf("title", "safe", sharedRef: true))])), StringComparison.Ordinal);

    [Fact]
    public void Markdown_FileFindingWithAFix_PrintsTheFixLineAfterItsSnippet()
    {
        using TempDirectory repo = new();
        _ = repo.WriteFile("src/A.cs", "line one\nvar bad = 1;\nline three\n");

        string[] lines = Lines(Markdown(ReportOf([FileFinding(DetailsOf(safety: "safe", command: "dotnet format"))]), repo.Path));

        AssertFollowedBy(lines, "- `src/A.cs`:2: message of the file finding", "    `var bad = 1;`", "  fix (safe): `dotnet format`");
    }

    [Fact]
    public void Markdown_FileFindingWithAFixAndNoSnippet_PrintsTheFixLineRightAfterIt()
    {
        string[] lines = Lines(Markdown(ReportOf([FileFinding(DetailsOf(safety: "safe", command: "dotnet format"))])));

        AssertFollowedBy(lines, "- `src/A.cs`:2: message of the file finding", "  fix (safe): `dotnet format`");
    }

    // ---- Markdown: settings, advisory, not checked

    [Fact]
    public void Markdown_Settings_PrintOneLinePerSettingRightAfterTheStatusLine()
    {
        CheckReportSections sections = new(
            [new ReportSetting(Key: "a", Default: "1", Value: "2", Ceiling: null, HeaderLine: "a is 2 (default 1)"), new ReportSetting(Key: "b", Default: "x", Value: "y", Ceiling: "z", HeaderLine: "b is y")],
            NotChecked: null,
            Advisory: null);

        string[] lines = Lines(Markdown(ReportOf([], sections)));

        Assert.Equal("sy11a-lint: 0 findings in 0 rules", lines[0]);
        Assert.Equal("- setting: a is 2 (default 1) (sy11a-analyzers.json)", lines[1]);
        Assert.Equal("- setting: b is y (sy11a-analyzers.json)", lines[2]);
    }

    [Fact]
    public void Markdown_Settings_ComeBeforeTheRunInfo()
    {
        CheckRunInfo run = new("full", BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: 1.5);
        CheckReport report = ReportOf([], new CheckReportSections(Settings: [new ReportSetting(Key: "a", Default: "1", Value: "2", Ceiling: null, HeaderLine: "a is 2")], NotChecked: null, Advisory: null)) with { Run = run };

        string[] lines = Lines(Markdown(report));

        Assert.True(IndexOf(lines, "- setting: a is 2 (sy11a-analyzers.json)") < IndexOf(lines, "build: 1.5 s"));
    }

    [Fact]
    public void Markdown_Advisory_PrintsTheSectionWithPathLineMessageAndDetail()
    {
        CheckReportSections sections = new(
            Settings: null,
            NotChecked: null,
            [
                new AdvisorySignal(Kind: "long-title", Path: "src/A.cs", Line: 7, Message: "too long", Detail: "72 of 50"),
                new AdvisorySignal(Kind: "odd-name", Path: "src/B.cs", Line: 0, Message: "odd", Detail: null),
                new AdvisorySignal(Kind: "generic", Path: null, Line: 0, Message: "no place", Detail: null),
            ]);

        string[] lines = Lines(Markdown(ReportOf([], sections)));

        AssertSection(lines, "## Advisory (not gated)", "- long-title `src/A.cs`:7: too long", "  72 of 50", "- odd-name `src/B.cs`: odd", "- generic: no place");
    }

    [Fact]
    public void Markdown_NotChecked_PrintsTheSectionWithOneLinePerRule()
    {
        CheckReportSections sections = new(Settings: null, NotChecked: [new NotCheckedRule(RuleId: "SYG0101", Reason: "no network"), new NotCheckedRule(RuleId: "SYG0102", Reason: "no remote")], Advisory: null);

        string[] lines = Lines(Markdown(ReportOf([], sections)));

        AssertSection(lines, "## Not checked", "- `SYG0101`: no network", "- `SYG0102`: no remote");
    }

    [Fact]
    public void Markdown_SectionOrder_IsFindingsThenReportOnlyThenAdvisoryThenNotChecked()
    {
        Finding note = new("SYG0003", "note", "a note", string.Empty, 0, 0, 0, 0, ["App"], []);
        CheckReportSections sections = new(
            [new ReportSetting(Key: "a", Default: "1", Value: "2", Ceiling: null, HeaderLine: "a is 2")],
            [new NotCheckedRule(RuleId: "SYG0101", Reason: "no network")],
            [new AdvisorySignal(Kind: "k", Path: null, Line: 0, Message: "m", Detail: null)]);

        string[] lines = Lines(Markdown(ReportOf([SubjectFinding(1, new FindingDetails(Subject: "title", FixSafety: null, FixCommand: null, FixSharedRef: null)), note], sections)));

        int setting = IndexOf(lines, "- setting: a is 2 (sy11a-analyzers.json)");
        int findings = IndexOf(lines, "## `SYG0001`: SYG0001");
        int reportOnly = IndexOf(lines, "## Report only (does not fail the gate)");
        int advisory = IndexOf(lines, "## Advisory (not gated)");
        int notChecked = IndexOf(lines, "## Not checked");
        Assert.True(setting is >= 0 && setting < findings);
        Assert.True(findings < reportOnly);
        Assert.True(reportOnly < advisory);
        Assert.True(advisory < notChecked);
    }

    [Fact]
    public void Markdown_ListsOnACleanReport_AreStillPrinted()
    {
        CheckReport report = new(CheckStatus.Clean, 0, [], [], [], [], Sections: new CheckReportSections(Settings: null, NotChecked: [new NotCheckedRule(RuleId: "SYG0101", Reason: "no network")], Advisory: null));

        string[] lines = Lines(Markdown(report));

        Assert.Equal("sy11a-lint: clean", lines[0]);
        Assert.Contains("## Not checked", lines, StringComparer.Ordinal);
    }

    [Fact]
    public void Markdown_EmptyLists_PrintNoSection()
    {
        string text = Markdown(ReportOf([], new CheckReportSections(Settings: [], NotChecked: [], Advisory: [])));

        Assert.Equal("sy11a-lint: 0 findings in 0 rules\n", text.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void Markdown_NullLists_PrintNoSection()
    {
        string text = Markdown(ReportOf([], new CheckReportSections(Settings: null, NotChecked: null, Advisory: null)));

        Assert.DoesNotContain("## Advisory", text, StringComparison.Ordinal);
        Assert.DoesNotContain("## Not checked", text, StringComparison.Ordinal);
        Assert.DoesNotContain("- setting:", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Sarif_JsonStaysParsableWithEveryNewFieldSet()
    {
        CheckReportSections sections = new(
            [new ReportSetting(Key: "k", Default: "a", Value: "b", Ceiling: "c", HeaderLine: "h")],
            [new NotCheckedRule(RuleId: "SYG0101", Reason: "r")],
            [new AdvisorySignal(Kind: "k", Path: "p", Line: 1, Message: "m", Detail: "d")]);
        CheckReport report = ReportOf([SubjectFinding(2, new FindingDetails(Subject: "title", FixSafety: "safe", FixCommand: "cmd", FixSharedRef: true)), FileFinding(new FindingDetails(Subject: null, FixSafety: "safe", FixCommand: "cmd", FixSharedRef: false))], sections);

        using MemoryStream stream = new();
        SarifReportWriter.Write(report, Root, "1.2.3", stream);

        using JsonDocument document = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(2, document.RootElement.GetProperty("runs")[0].GetProperty("results").GetArrayLength());
    }

    // ---- Markdown: repository text (paths and the snippet go through ShownText, as code spans)

    // A finding path that tries to forge a report line and clear the terminal.
    private const string ForgedPath = "src/A.cs\n- forged.cs:1: injected\u001b[2J";

    private const string ShownForgedPath = "`src/A.cs?- forged.cs:1: injected?[2J`";

    private static void AssertNoForgedLine(string text)
    {
        Assert.DoesNotContain('\u001b', text);
        Assert.DoesNotContain(Lines(text), line => line.StartsWith("- forged", StringComparison.Ordinal));
    }

    [Fact]
    public void Markdown_FindingPath_WithANewlineAndAnEscape_StaysOneLineWithQuestionMarks()
    {
        string text = MarkdownReport.Render(ReportOf([FindingAt(ForgedPath, 2)]), Root);

        string[] lines = Lines(text);
        Assert.Equal(["sy11a-lint: 1 finding in 0 rules", string.Empty, "## `SYG0002`: SYG0002", "- " + ShownForgedPath + ":2: message of the file finding", string.Empty], lines);
        AssertNoForgedLine(text);
    }

    [Fact]
    public void Markdown_OverflowFileList_WithANewlineAndAnEscape_StaysOneLineWithQuestionMarks()
    {
        string text = MarkdownReport.Render(ReportOf([FindingAt("src/B.cs", 2), FindingAt(ForgedPath, 2)]), Root, maxLocationsPerRule: 1);

        Assert.Contains("+1 more in " + ShownForgedPath, Lines(text), StringComparer.Ordinal);
        AssertNoForgedLine(text);
    }

    [Fact]
    public void Markdown_AdvisoryPath_WithANewlineAndAnEscape_StaysOneLineWithQuestionMarks()
    {
        CheckReportSections sections = new(Settings: null, NotChecked: null, [new AdvisorySignal(Kind: "k", Path: ForgedPath, Line: 3, Message: "m", Detail: null)]);

        string text = MarkdownReport.Render(ReportOf([], sections), Root);

        Assert.Contains("- k " + ShownForgedPath + ":3: m", Lines(text), StringComparer.Ordinal);
        AssertNoForgedLine(text);
    }

    [Fact]
    public void Markdown_OtherConfigurationPath_WithANewlineAndAnEscape_StaysOneLineWithQuestionMarks()
    {
        CheckRunInfo run = new("full", BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: null,
            OtherConfigurations: [new RunOtherConfiguration("A", ForgedPath, "Release")]);

        string text = MarkdownReport.Render(ReportOf([]) with { Run = run }, Root);

        Assert.Contains("- `A` (`Release`) " + ShownForgedPath, Lines(text), StringComparer.Ordinal);
        AssertNoForgedLine(text);
    }

    [Fact]
    public void Markdown_FindingPath_Of300Characters_IsNotCut()
    {
        string path = "src/" + new string('p', 293) + ".cs";

        string text = MarkdownReport.Render(ReportOf([FindingAt(path, 2)]), Root);

        Assert.Contains("- `" + path + "`:2: message of the file finding", Lines(text), StringComparer.Ordinal);
    }

    [Fact]
    public void Markdown_FindingPath_WithBidiAndSeparatorCharacters_ShowsQuestionMarks()
    {
        string text = MarkdownReport.Render(ReportOf([FindingAt("src/\u202Ea\u2066b\u2028c\u2029.cs", 2)]), Root);

        Assert.Contains("- `src/?a?b?c?.cs`:2: message of the file finding", Lines(text), StringComparer.Ordinal);
        Assert.DoesNotContain('\u2028', text);
        Assert.DoesNotContain('\u2029', text);
    }

    [Fact]
    public void Markdown_Snippet_LongerThan200WithAnEscape_IsCutTo200WithAQuestionMark()
    {
        using TempDirectory repo = new();
        _ = repo.WriteFile("src/A.cs", "line one\nvar s = \"\u001b[2J" + new string('x', 290) + "\";\nline three\n");

        string[] lines = Lines(MarkdownReport.Render(ReportOf([FindingAt("src/A.cs", 2)]), repo.Path));

        int at = Array.IndexOf(lines, "- `src/A.cs`:2: message of the file finding");
        Assert.True(at >= 0);
        string snippet = lines[at + 1];
        Assert.Equal("    `var s = \"?[2J" + new string('x', 187) + "`", snippet);
        Assert.Equal(4 + 1 + 200 + 1, snippet.Length);
    }

    [Fact]
    public void Markdown_Snippet_WithASurrogatePairAcrossThe200Boundary_KeepsNoHalf()
    {
        using TempDirectory repo = new();
        _ = repo.WriteFile("src/A.cs", new string('x', 199) + "\U0001F600tail\n");

        string[] lines = Lines(MarkdownReport.Render(ReportOf([FindingAt("src/A.cs", line: 1)]), repo.Path));

        int at = Array.IndexOf(lines, "- `src/A.cs`:1: message of the file finding");
        Assert.True(at >= 0);
        Assert.Equal("    `" + new string('x', 199) + "`", lines[at + 1]);
    }
}
