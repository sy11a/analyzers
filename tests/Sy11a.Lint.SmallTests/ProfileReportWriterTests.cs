using Sy11a.Gate.Workspace;
using System.Globalization;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.SmallTests;

public sealed class ProfileReportWriterTests : IDisposable
{
    private readonly string _workspace = Directory.CreateTempSubdirectory("sy11a-reports-").FullName;

    public void Dispose() => Directory.Delete(_workspace, recursive: true);

    [Fact]
    public void Write_KeepsOnlyTheNewestReportPairsAndLeavesOtherFilesAlone()
    {
        string reports = Path.Combine(_workspace, "reports");
        _ = Directory.CreateDirectory(reports);
        const int existing = ProfileDefaults.ReportsKept + 5;
        string[] stamps = [.. Enumerable.Range(1, existing).Select(i => string.Create(CultureInfo.InvariantCulture, $"20200101-000000-{i:D3}"))];
        foreach (string stamp in stamps)
        {
            File.WriteAllText(Path.Combine(reports, stamp + "-check.json"), "{}");
            File.WriteAllText(Path.Combine(reports, stamp + "-check.md"), "md");
        }

        File.WriteAllText(Path.Combine(reports, "operator-notes.txt"), "keep me");
        File.WriteAllText(Path.Combine(reports, "20200101-000000-000-other.json"), "keep me too");

        string jsonPath = WorkspaceReportWriter.Write(_workspace, Report(), "markdown", ProfileReportWriter.Tool);

        Assert.Equal(reports, Path.GetDirectoryName(jsonPath));
        HashSet<string> json = new(Directory.GetFiles(reports, "*-check.json").Select(f => Path.GetFileName(f)), StringComparer.Ordinal);
        HashSet<string> markdown = new(Directory.GetFiles(reports, "*-check.md").Select(f => Path.GetFileName(f)), StringComparer.Ordinal);
        Assert.Equal(ProfileDefaults.ReportsKept, json.Count);
        Assert.Equal(ProfileDefaults.ReportsKept, markdown.Count);
        Assert.Contains(Path.GetFileName(jsonPath), json);

        // The newest ReportsKept-1 old pairs survive next to the new one; the oldest ones are gone.
        string[] survivors = [.. stamps.Skip(existing - (ProfileDefaults.ReportsKept - 1)).Select(s => s + "-check.json")];
        Assert.All(survivors, s => Assert.Contains(s, json));
        Assert.DoesNotContain(stamps[0] + "-check.json", json);
        Assert.DoesNotContain(stamps[0] + "-check.md", markdown);
        Assert.True(File.Exists(Path.Combine(reports, "operator-notes.txt")));
        Assert.True(File.Exists(Path.Combine(reports, "20200101-000000-000-other.json")));
        Assert.Equal("markdown", File.ReadAllText(Path.ChangeExtension(jsonPath, ".md")));
    }

    [Fact]
    public void RenderMarkdown_ShowsStatusLineThenFailingThenNearby()
    {
        ProfileReport report = Report() with
        {
            Status = "findings",
            ExitCode = 1,
            Failing = [Finding("CA1822", "App/A.cs", 12)],
            Nearby = [Finding("CA1812", "App/A.cs", 3)],
            UnchangedFileFindings = 4,
        };

        string[] lines = ProfileReportWriter.RenderMarkdown(report).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(
            ["sy11a-lint: findings vs base (0123456): 1 failing, 1 nearby, 4 unchanged-file findings", "## Failing", "- App/A.cs:12 CA1822 message", "## Nearby", "- App/A.cs:3 CA1812 message"],
            lines);
    }

    [Fact]
    public void RenderMarkdown_CapsTheNearbyListAndListsProblems()
    {
        ProfileReport report = Report() with
        {
            Nearby = [.. Enumerable.Range(1, 60).Select(i => Finding("CA1822", "App/A.cs", i))],
            Problems = [new ProfileProblem("SY-NOTBUILT", "Lib has build errors")],
        };

        string markdown = ProfileReportWriter.RenderMarkdown(report);

        Assert.Contains("... and 10 more", markdown, StringComparison.Ordinal);
        Assert.Contains("- SY-NOTBUILT: Lib has build errors", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("## Failing", markdown, StringComparison.Ordinal);
        Assert.Contains(", 1 problem", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderMarkdown_ListsTheBypassesInForceAfterNearbyAndCountsThemInTheStatusLine()
    {
        ProfileReport report = Report() with
        {
            Nearby = [Finding("CA1812", "App/A.cs", 3)],
            Bypasses =
            [
                new ProfileBypass("SY-NOWARN", "CA1822 is in NoWarn", "App/App.csproj", 7, ["App/a.cs", "App/b.cs"]),
                new ProfileBypass("SY-SEVERITY", "CA1861 severity none", ".editorconfig", 2, ["App/a.cs"]),
            ],
        };

        string[] lines = ProfileReportWriter.RenderMarkdown(report).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(
            [
                "sy11a-lint: clean vs base (0123456): 0 failing, 1 nearby, 0 unchanged-file findings, 2 bypasses in force",
                "## Nearby",
                "- App/A.cs:3 CA1812 message",
                "## Bypasses in force",
                "- SY-NOWARN App/App.csproj:7 (covers 2 changed files): CA1822 is in NoWarn",
                "- SY-SEVERITY .editorconfig:2 (covers 1 changed file): CA1861 severity none",
            ],
            lines);
    }

    [Fact]
    public void RenderMarkdown_WithoutBypasses_HasNoBypassesSection()
    {
        string markdown = ProfileReportWriter.RenderMarkdown(Report());

        Assert.DoesNotContain("Bypasses in force", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("bypass", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderMarkdown_CapsTheBypassesList()
    {
        ProfileReport report = Report() with
        {
            Bypasses = [.. Enumerable.Range(1, 55).Select(i => new ProfileBypass("SY-NOWARN", "m", "App/App.csproj", i, []))],
        };

        string markdown = ProfileReportWriter.RenderMarkdown(report);

        Assert.Contains("... and 5 more", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_PutsTheBypassesInTheJsonReport()
    {
        ProfileReport report = Report() with
        {
            Bypasses = [new ProfileBypass("SY-NOWARN", "m", "App/App.csproj", 7, ["App/a.cs"])],
        };

        string jsonPath = WorkspaceReportWriter.Write(_workspace, report, "md", ProfileReportWriter.Tool);

        System.Text.Json.Nodes.JsonNode bypass = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(jsonPath))!["bypasses"]![0]!;
        Assert.Equal("SY-NOWARN", (string)bypass["ruleId"]!);
        Assert.Equal("App/App.csproj", (string)bypass["path"]!);
        Assert.Equal(7, (int)bypass["line"]!);
        Assert.Equal("App/a.cs", (string)bypass["coversChangedFiles"]![0]!);
    }

    private static ProfileFinding Finding(string rule, string path, int line)
        => new(rule, "error", "message", path, line, 1, line, 5);

    private static ProfileReport Report()
        => new(1, "clean", 0, "base", "0123456789abcdef", 1, "1.0.0", "2026-10-15T00:00:00.0000000Z", [], [], [], [], 0);
}
