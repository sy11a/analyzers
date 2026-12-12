using System.Globalization;
using System.Text.Json.Nodes;
using Sy11a.Gate.Workspace;

namespace Sy11a.Gate.Tests;

public sealed class WorkspaceReportWriterTests : IDisposable
{
    private static readonly WorkspaceTool _arch = new("sy11a-arch", "arch", 3);

    private readonly string _workspace = Directory.CreateTempSubdirectory("sy11a-wsreports-").FullName;

    public void Dispose() => Directory.Delete(_workspace, recursive: true);

    [Fact]
    public void Write_NamesTheFilesAfterTheToolSuffix()
    {
        string jsonPath = WorkspaceReportWriter.Write(_workspace, Report(), "md", _arch);

        string name = Path.GetFileName(jsonPath);
        Assert.Matches(@"^\d{8}-\d{6}-\d{3}-arch\.json$", name);
        Assert.True(File.Exists(Path.ChangeExtension(jsonPath, ".md")));
        Assert.EndsWith("-arch.md", Path.GetFileName(Path.ChangeExtension(jsonPath, ".md")), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(jsonPath)!, "*-check.*"));
    }

    [Fact]
    public void RenderMarkdown_StatusLineOpensWithTheToolName()
    {
        string markdown = WorkspaceReportWriter.RenderMarkdown(Report(), _arch);

        Assert.StartsWith("sy11a-arch: clean vs base (0123456): ", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_PrunesOnlyTheCallingToolsOldestPairs()
    {
        string reports = SeedReports(checkPairs: 5, archPairs: 5);

        string jsonPath = WorkspaceReportWriter.Write(_workspace, Report(), "md", _arch);

        HashSet<string> arch = new(Directory.GetFiles(reports, "*-arch.json").Select(f => Path.GetFileName(f)), StringComparer.Ordinal);
        Assert.Equal(3, arch.Count);
        Assert.Equal(3, Directory.GetFiles(reports, "*-arch.md").Length);
        Assert.Contains(Path.GetFileName(jsonPath), arch);
        Assert.Contains(Stamp(5) + "-arch.json", arch);
        Assert.Contains(Stamp(4) + "-arch.json", arch);
        Assert.False(File.Exists(Path.Combine(reports, Stamp(1) + "-arch.md")));
        Assert.Equal(5, Directory.GetFiles(reports, "*-check.json").Length);
        Assert.Equal(5, Directory.GetFiles(reports, "*-check.md").Length);
        Assert.True(File.Exists(Path.Combine(reports, "operator-notes.txt")));
    }

    [Theory]
    [InlineData("arch")]
    [InlineData("check")]
    public void Write_PruneLeavesTheOperatorsOwnFilesOfTheToolSuffix(string suffix)
    {
        WorkspaceTool tool = new("sy11a-" + suffix, suffix, 3);
        string reports = Path.Combine(_workspace, "reports");
        _ = Directory.CreateDirectory(reports);
        string[] operatorFiles = ["0-" + suffix + ".md", "0-" + suffix + ".json", "notes-" + suffix + ".md", "notes-" + suffix + ".json"];
        foreach (string name in operatorFiles)
        {
            File.WriteAllText(Path.Combine(reports, name), "keep me");
        }

        for (int i = 1; i <= 5; i++)
        {
            File.WriteAllText(Path.Combine(reports, Stamp(i) + "-" + suffix + ".json"), "{}");
            File.WriteAllText(Path.Combine(reports, Stamp(i) + "-" + suffix + ".md"), "md");
        }

        _ = WorkspaceReportWriter.Write(_workspace, Report(), "md", tool);

        foreach (string name in operatorFiles)
        {
            Assert.True(File.Exists(Path.Combine(reports, name)), name);
        }

        Assert.Equal(tool.ReportsKept, Directory.GetFiles(reports, "*-" + suffix + ".json").Length - 2);
        Assert.False(File.Exists(Path.Combine(reports, Stamp(1) + "-" + suffix + ".md")));
        Assert.False(File.Exists(Path.Combine(reports, Stamp(3) + "-" + suffix + ".json")));
        Assert.True(File.Exists(Path.Combine(reports, Stamp(4) + "-" + suffix + ".json")));
    }

    [Theory]
    [InlineData("arch")]
    [InlineData("check")]
    public void Write_PruneIgnoresNearMissNamesAndDoesNotDeleteThem(string suffix)
    {
        WorkspaceTool tool = new("sy11a-" + suffix, suffix, 3);
        string reports = Path.Combine(_workspace, "reports");
        _ = Directory.CreateDirectory(reports);
        string[] nearMisses =
        [
            "x20260101-000000-000-" + suffix + ".json",
            "20260101-000000-00-" + suffix + ".json",
            "20261399-000000-000-" + suffix + ".md",
        ];
        foreach (string name in nearMisses)
        {
            File.WriteAllText(Path.Combine(reports, name), "keep me");
        }

        for (int i = 1; i <= 3; i++)
        {
            File.WriteAllText(Path.Combine(reports, Stamp(i) + "-" + suffix + ".json"), "{}");
            File.WriteAllText(Path.Combine(reports, Stamp(i) + "-" + suffix + ".md"), "md");
        }

        _ = WorkspaceReportWriter.Write(_workspace, Report(), "md", tool);

        foreach (string name in nearMisses)
        {
            Assert.True(File.Exists(Path.Combine(reports, name)), name);
        }

        Assert.False(File.Exists(Path.Combine(reports, Stamp(1) + "-" + suffix + ".json")));
        Assert.False(File.Exists(Path.Combine(reports, Stamp(1) + "-" + suffix + ".md")));
        Assert.True(File.Exists(Path.Combine(reports, Stamp(2) + "-" + suffix + ".json")));
        Assert.True(File.Exists(Path.Combine(reports, Stamp(3) + "-" + suffix + ".md")));
    }

    [Fact]
    public void Write_WithoutATool_OmitsTheToolPropertyAndKeepsTheLegacyBytes()
    {
        string jsonPath = WorkspaceReportWriter.Write(_workspace, Report(), "md", _arch);

        const string expected = """
            {
              "schemaVersion": 1,
              "status": "clean",
              "exitCode": 0,
              "baseRef": "base",
              "baseSha": "0123456789abcdef",
              "changedFiles": 1,
              "toolVersion": "1.0.0",
              "createdUtc": "2026-10-15T00:00:00.0000000Z",
              "failing": [],
              "nearby": [],
              "bypasses": [],
              "problems": [],
              "unchangedFileFindings": 0
            }
            """;
        string actual = File.ReadAllText(jsonPath).ReplaceLineEndings("\n");
        Assert.Equal(expected.ReplaceLineEndings("\n"), actual);
        Assert.Null(JsonNode.Parse(actual)!.AsObject()["tool"]);
    }

    [Fact]
    public void Write_WithATool_WritesTheToolProperty()
    {
        string jsonPath = WorkspaceReportWriter.Write(_workspace, Report() with { Tool = "sy11a-arch" }, "md", _arch);

        string json = File.ReadAllText(jsonPath);
        Assert.Contains("\"tool\": \"sy11a-arch\"", json, StringComparison.Ordinal);
        Assert.Equal("sy11a-arch", (string?)JsonNode.Parse(json)!["tool"]);
    }

    [Fact]
    public void EmptyBypasses_NoSectionNoCountButAnEmptyJsonArray()
    {
        ProfileReport report = Report();

        string markdown = WorkspaceReportWriter.RenderMarkdown(report, _arch);
        string json = File.ReadAllText(WorkspaceReportWriter.Write(_workspace, report, markdown, _arch));

        Assert.DoesNotContain("## Bypasses in force", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("bypass", markdown, StringComparison.Ordinal);
        Assert.Contains("\"bypasses\": []", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Bypasses_ShowInTheSectionAndTheStatusLine()
    {
        ProfileReport report = Report() with { Bypasses = [new ProfileBypass("CA1822", "off", ".editorconfig", 4, ["A.cs"])] };

        string markdown = WorkspaceReportWriter.RenderMarkdown(report, _arch);

        Assert.Contains(", 1 bypass in force", markdown, StringComparison.Ordinal);
        Assert.Contains("## Bypasses in force", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "sy11a-arch: clean vs base: 0 failing, 0 nearby, 0 unchanged-file findings\n")]
    [InlineData("", "sy11a-arch: clean vs base: 0 failing, 0 nearby, 0 unchanged-file findings\n")]
    [InlineData("abcdef", "sy11a-arch: clean vs base (abcdef): 0 failing, 0 nearby, 0 unchanged-file findings\n")]
    [InlineData("abcdefg", "sy11a-arch: clean vs base (abcdefg): 0 failing, 0 nearby, 0 unchanged-file findings\n")]
    [InlineData("0123456789abcdef", "sy11a-arch: clean vs base (0123456): 0 failing, 0 nearby, 0 unchanged-file findings\n")]
    public void StatusLine_ShowsTheShortBaseShaOnlyWhenThereIsOne(string? baseSha, string expected)
    {
        string markdown = WorkspaceReportWriter.RenderMarkdown(Report() with { BaseSha = baseSha }, _arch);

        Assert.Equal(expected, FirstLine(markdown));
    }

    [Theory]
    [InlineData(0, "0 unchanged-file findings")]
    [InlineData(1, "1 unchanged-file finding")]
    [InlineData(2, "2 unchanged-file findings")]
    public void StatusLine_PluralisesTheUnchangedFileFindings(int count, string expected)
    {
        string markdown = WorkspaceReportWriter.RenderMarkdown(Report() with { UnchangedFileFindings = count }, _arch);

        Assert.Equal("sy11a-arch: clean vs base (0123456): 0 failing, 0 nearby, " + expected + "\n", FirstLine(markdown));
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(1, ", 1 bypass in force")]
    [InlineData(2, ", 2 bypasses in force")]
    public void StatusLine_PluralisesTheBypasses(int count, string expected)
    {
        ProfileBypass[] bypasses = [.. Enumerable.Range(0, count).Select(i => new ProfileBypass("CA1822", "off", ".editorconfig", i + 1, ["A.cs"]))];

        string markdown = WorkspaceReportWriter.RenderMarkdown(Report() with { Bypasses = bypasses }, _arch);

        Assert.Equal(StatusPrefix + expected + "\n", FirstLine(markdown));
    }

    [Fact]
    public void StatusLine_NullAcceptedAddsNothing()
        => Assert.Equal(StatusPrefix + "\n", FirstLine(WorkspaceReportWriter.RenderMarkdown(Report() with { Accepted = null }, _arch)));

    [Fact]
    public void StatusLine_EmptyAcceptedAddsNothing()
        => Assert.Equal(StatusPrefix + "\n", FirstLine(WorkspaceReportWriter.RenderMarkdown(Report() with { Accepted = [] }, _arch)));

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void StatusLine_CountsTheAcceptedFindingsWithoutPluralising(int count)
    {
        ProfileAcceptedFinding[] accepted = [.. Enumerable.Range(0, count).Select(i => new ProfileAcceptedFinding(Finding(i + 1), "fine", "2026-10-15"))];

        string markdown = WorkspaceReportWriter.RenderMarkdown(Report() with { Accepted = accepted }, _arch);

        Assert.Equal(StatusPrefix + ", " + count.ToString(CultureInfo.InvariantCulture) + " accepted\n", FirstLine(markdown));
    }

    [Fact]
    public void StatusLine_NullExpiredVerdictsAddsNothing()
        => Assert.Equal(StatusPrefix + "\n", FirstLine(WorkspaceReportWriter.RenderMarkdown(Report() with { ExpiredVerdicts = null }, _arch)));

    [Fact]
    public void StatusLine_EmptyExpiredVerdictsAddsNothing()
        => Assert.Equal(StatusPrefix + "\n", FirstLine(WorkspaceReportWriter.RenderMarkdown(Report() with { ExpiredVerdicts = [] }, _arch)));

    [Theory]
    [InlineData(1, ", 1 expired verdict")]
    [InlineData(2, ", 2 expired verdicts")]
    public void StatusLine_PluralisesTheExpiredVerdicts(int count, string expected)
    {
        ProfileExpiredVerdict[] expired = [.. Enumerable.Range(0, count).Select(i => new ProfileExpiredVerdict("SYA0101", "N.T.M" + i.ToString(CultureInfo.InvariantCulture), "gone", "fine", "2026-10-15"))];

        string markdown = WorkspaceReportWriter.RenderMarkdown(Report() with { ExpiredVerdicts = expired }, _arch);

        Assert.Equal(StatusPrefix + expected + "\n", FirstLine(markdown));
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(1, ", 1 problem")]
    [InlineData(2, ", 2 problems")]
    public void StatusLine_PluralisesTheProblems(int count, string expected)
    {
        ProfileProblem[] problems = [.. Enumerable.Range(0, count).Select(i => new ProfileProblem("P" + i.ToString(CultureInfo.InvariantCulture), "broken"))];

        string markdown = WorkspaceReportWriter.RenderMarkdown(Report() with { Problems = problems }, _arch);

        Assert.Equal(StatusPrefix + expected + "\n", FirstLine(markdown));
    }

    [Fact]
    public void StatusLine_WithEveryPartListsThemInOrder()
    {
        ProfileReport report = Report() with
        {
            Failing = [Finding(1)],
            Nearby = [Finding(2), Finding(3)],
            UnchangedFileFindings = 4,
            Bypasses = [new ProfileBypass("CA1822", "off", ".editorconfig", 1, ["A.cs"])],
            Accepted = [new ProfileAcceptedFinding(Finding(5), "fine", "2026-10-15")],
            ExpiredVerdicts = [new ProfileExpiredVerdict("SYA0101", "N.T.M", "gone", "fine", "2026-10-15")],
            Warnings = [Finding(6) with { Kind = "quality", Effect = "warn" }],
            Problems = [new ProfileProblem("P1", "broken")],
        };

        string markdown = WorkspaceReportWriter.RenderMarkdown(report, _arch);

        Assert.Equal(
            "sy11a-arch: clean vs base (0123456): 1 failing, 2 nearby, 4 unchanged-file findings, 1 bypass in force, 1 accepted, 1 expired verdict, 1 warning, 1 problem\n",
            FirstLine(markdown));
    }

    [Fact]
    public void Write_KnownIdFindingsWithoutWarnings_KeepTheSchemaOneBytes()
    {
        ProfileReport report = Report() with { Status = "findings", ExitCode = 1, Failing = [Finding(3)], Nearby = [Finding(9)] };

        string jsonPath = WorkspaceReportWriter.Write(_workspace, report, "md", _arch);

        const string expected = """
            {
              "schemaVersion": 1,
              "status": "findings",
              "exitCode": 1,
              "baseRef": "base",
              "baseSha": "0123456789abcdef",
              "changedFiles": 1,
              "toolVersion": "1.0.0",
              "createdUtc": "2026-10-15T00:00:00.0000000Z",
              "failing": [
                {
                  "ruleId": "CA1822",
                  "level": "error",
                  "message": "msg",
                  "path": "A.cs",
                  "startLine": 3,
                  "startColumn": 1,
                  "endLine": 3,
                  "endColumn": 2
                }
              ],
              "nearby": [
                {
                  "ruleId": "CA1822",
                  "level": "error",
                  "message": "msg",
                  "path": "A.cs",
                  "startLine": 9,
                  "startColumn": 1,
                  "endLine": 9,
                  "endColumn": 2
                }
              ],
              "bypasses": [],
              "problems": [],
              "unchangedFileFindings": 0
            }
            """;
        Assert.Equal(expected.ReplaceLineEndings("\n"), File.ReadAllText(jsonPath).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Write_WithWarnings_PutsThemInTheJsonWithTheirKindAndEffect()
    {
        ProfileReport report = Report() with
        {
            Failing = [Finding(3) with { RuleId = "CA9999", Kind = "unknown", Effect = "block" }],
            Warnings = [Finding(5) with { Kind = "consistency", Effect = "warn" }],
        };

        JsonObject root = JsonNode.Parse(File.ReadAllText(WorkspaceReportWriter.Write(_workspace, report, "md", _arch)))!.AsObject();

        JsonObject warning = root["warnings"]!.AsArray().Single()!.AsObject();
        Assert.Equal(("CA1822", 5, "consistency", "warn"), ((string?)warning["ruleId"], (int?)warning["startLine"], (string?)warning["kind"], (string?)warning["effect"]));
        JsonObject failing = root["failing"]!.AsArray().Single()!.AsObject();
        Assert.Equal(("unknown", "block"), ((string?)failing["kind"], (string?)failing["effect"]));
    }

    [Fact]
    public void RenderMarkdown_ListsTheWarningsAfterFailingAndBeforeNearby()
    {
        ProfileReport report = Report() with
        {
            Status = "findings",
            ExitCode = 1,
            Failing = [Finding(1)],
            Warnings = [Finding(2) with { Kind = "quality", Effect = "warn" }, Finding(3) with { Kind = "consistency", Effect = "warn" }],
            Nearby = [Finding(4)],
        };

        string[] lines = WorkspaceReportWriter.RenderMarkdown(report, _arch).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(
            [
                "sy11a-arch: findings vs base (0123456): 1 failing, 1 nearby, 0 unchanged-file findings, 2 warnings",
                "## Failing",
                "- A.cs:1 CA1822 msg",
                "## Warnings on changed lines",
                "- A.cs:2 CA1822 msg",
                "- A.cs:3 CA1822 msg",
                "## Nearby",
                "- A.cs:4 CA1822 msg",
            ],
            lines);
    }

    [Fact]
    public void RenderMarkdown_WithoutWarnings_HasNoWarningsSectionAndNoCount()
    {
        string markdown = WorkspaceReportWriter.RenderMarkdown(Report() with { Failing = [Finding(1)], Warnings = [] }, _arch);

        Assert.DoesNotContain("## Warnings on changed lines", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("warning", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, ", 1 warning")]
    [InlineData(2, ", 2 warnings")]
    public void StatusLine_PluralisesTheWarnings(int count, string expected)
    {
        ProfileFinding[] warnings = [.. Enumerable.Range(0, count).Select(i => Finding(i + 1) with { Kind = "quality", Effect = "warn" })];

        string markdown = WorkspaceReportWriter.RenderMarkdown(Report() with { Warnings = warnings }, _arch);

        Assert.Equal(StatusPrefix + expected + "\n", FirstLine(markdown));
    }

    [Fact]
    public void RenderMarkdown_AFindingWithNoKind_SaysItBlocks_AndAKnownOneDoesNot()
    {
        ProfileReport report = Report() with
        {
            Failing = [Finding(1) with { RuleId = "CA9999", Kind = "unknown", Effect = "block" }, Finding(2)],
            Warnings = [Finding(3) with { Kind = "quality", Effect = "warn" }],
        };

        string markdown = WorkspaceReportWriter.RenderMarkdown(report, _arch).Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Contains("\n- A.cs:1 CA9999 msg (no kind: blocks)\n- A.cs:2 CA1822 msg\n", markdown, StringComparison.Ordinal);
        Assert.Contains("\n- A.cs:3 CA1822 msg\n", markdown, StringComparison.Ordinal);
        Assert.Equal(markdown.IndexOf("(no kind: blocks)", StringComparison.Ordinal), markdown.LastIndexOf("(no kind: blocks)", StringComparison.Ordinal));
    }

    private const string StatusPrefix = "sy11a-arch: clean vs base (0123456): 0 failing, 0 nearby, 0 unchanged-file findings";

    private static string FirstLine(string markdown)
    {
        int end = markdown.IndexOf('\n', StringComparison.Ordinal);
        return markdown[..(end + 1)].Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static ProfileFinding Finding(int line) => new("CA1822", "error", "msg", "A.cs", line, 1, line, 2);

    private static string Stamp(int i) => string.Create(CultureInfo.InvariantCulture, $"20200101-000000-{i:D3}");

    private string SeedReports(int checkPairs, int archPairs)
    {
        string reports = Path.Combine(_workspace, "reports");
        _ = Directory.CreateDirectory(reports);
        for (int i = 1; i <= Math.Max(checkPairs, archPairs); i++)
        {
            if (i <= checkPairs)
            {
                File.WriteAllText(Path.Combine(reports, Stamp(i) + "-check.json"), "{}");
                File.WriteAllText(Path.Combine(reports, Stamp(i) + "-check.md"), "md");
            }

            if (i <= archPairs)
            {
                File.WriteAllText(Path.Combine(reports, Stamp(i) + "-arch.json"), "{}");
                File.WriteAllText(Path.Combine(reports, Stamp(i) + "-arch.md"), "md");
            }
        }

        File.WriteAllText(Path.Combine(reports, "operator-notes.txt"), "keep me");
        return reports;
    }

    private static ProfileReport Report()
        => new(1, "clean", 0, "base", "0123456789abcdef", 1, "1.0.0", "2026-10-15T00:00:00.0000000Z", [], [], [], [], 0);
}
