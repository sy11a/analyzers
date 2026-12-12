using Sy11a.Arch.Cli;
using Sy11a.Gate;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The report-only sections <c>sy11a-arch check</c> appends to the Markdown (0004 R-011, R-031, R-056), through the tool.
/// Nothing in them changes the exit code or the SARIF.
/// </summary>
public sealed class ArchReportSectionsTests
{
    private const string Heading = "Report only (does not fail the gate)";

    // Core -> Extras is a debt edge no use of App needs: stale, and SYA1103.
    private const string DebtManifest =
        "version: 1\n"
        + "modules:\n"
        + "  Core: [\"App.*\"]\n"
        + "  Extras: [\"Lib.*\"]\n"
        + "rules:\n"
        + "  - from: Core\n"
        + "    to: [Extras]\n"
        + "    principle: p\n"
        + "    debt: true\n"
        + "    reason: \"legacy\"\n";

    private const string Hostile = "\n- FORGED\u001b\u202eb";

    private const string CleanedHostile = "?- FORGED??b";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string SarifOf(TempDirectory directory) => directory.Combine("artifacts", "sy11a-arch", "check.sarif");

    private static int Count(string text, string fragment)
    {
        int count = 0;
        for (int at = text.IndexOf(fragment, StringComparison.Ordinal); at >= 0; at = text.IndexOf(fragment, at + fragment.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    [Fact]
    public async Task Full_HasTheReportOnlyHeadingThenTheDiagramTheDebtListTheMetricsLcom4AndTheCouplingInThatOrderAsync()
    {
        using TempDirectory directory = new();
        string solution = await ReportFixtures.CouplingRepositoryAsync(directory, DebtManifest, git: true, Token);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);

        Assert.True(run.ExitCode is 1, run.Describe());
        string output = run.Output.ReplaceLineEndings("\n");
        int[] positions =
        [
            output.IndexOf(Heading, StringComparison.Ordinal),
            output.IndexOf("```mermaid", StringComparison.Ordinal),
            output.IndexOf("### Debt edges", StringComparison.Ordinal),
            output.IndexOf("### Ca / Ce / I / A / D by project", StringComparison.Ordinal),
            output.IndexOf("### Ca / Ce / I / A / D by manifest module", StringComparison.Ordinal),
            output.IndexOf("### LCOM4", StringComparison.Ordinal),
            output.IndexOf("### Change coupling (code-maat)", StringComparison.Ordinal),
        ];
        Assert.All(positions, p => Assert.True(p >= 0, run.Describe()));
        Assert.Equal(positions.Order(), positions);
        Assert.Equal(1, Count(output, Heading));
        Assert.Contains(ReportFixtures.CouplingTop, output, StringComparison.Ordinal);
        Assert.Contains("Core -> Extras", output, StringComparison.Ordinal);
        Assert.Contains("legacy", output, StringComparison.Ordinal);
        Assert.Contains("stale", output, StringComparison.Ordinal);
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        _ = Assert.Single(report.Of("SYA1103"));
    }

    [Fact]
    public async Task Full_TheSarifHasNoResultsFromTheSectionsAndTheExitCodeStaysCleanAsync()
    {
        using TempDirectory directory = new();
        string solution = await ReportFixtures.CouplingRepositoryAsync(directory, ReportFixtures.Clean, git: true, Token);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Contains("### Change coupling (code-maat)", run.Output, StringComparison.Ordinal);
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        Assert.Empty(report.Results);
        Assert.Empty(report.ProblemIds);
    }

    [Fact]
    public async Task Full_WithoutAGitRepositoryTheSectionSaysSoAndTheExitCodeIsUnchangedAsync()
    {
        using TempDirectory withGit = new();
        using TempDirectory withoutGit = new();
        string gitSolution = await ReportFixtures.CouplingRepositoryAsync(withGit, ReportFixtures.Clean, git: true, Token);
        string plainSolution = await ReportFixtures.CouplingRepositoryAsync(withoutGit, ReportFixtures.Clean, git: false, Token);

        CommandRun withHistory = await ArchTool.RunAsync(withGit.Path, Token, "check", "--full", gitSolution);
        CommandRun withoutHistory = await ArchTool.RunAsync(withoutGit.Path, Token, "check", "--full", plainSolution);

        Assert.True(withHistory.ExitCode is 0, withHistory.Describe());
        Assert.True(withoutHistory.ExitCode is 0, withoutHistory.Describe());
        Assert.Contains("No git repository or git history unavailable; change coupling skipped.", withoutHistory.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("change coupling skipped", withHistory.Output, StringComparison.Ordinal);
        SarifReport report = await SarifReport.ReadAsync(SarifOf(withoutGit), Token);
        Assert.Empty(report.Results);
    }

    [Fact]
    public async Task Affected_HasOnlyTheAffectedProjectsRowsAndNoModuleRowsDiagramOrDebtListAsync()
    {
        using TempDirectory directory = new();
        string solution = await ReportFixtures.CouplingRepositoryAsync(directory, DebtManifest, git: true, Token);
        await File.AppendAllTextAsync(directory.Combine("App", "A.cs"), "// edited\n", Token);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "HEAD", solution);

        string output = run.Output.ReplaceLineEndings("\n");
        Assert.True(run.ExitCode is 0 or 1, run.Describe());
        Assert.Contains(Heading, output, StringComparison.Ordinal);
        Assert.Contains("### Ca / Ce / I / A / D by project", output, StringComparison.Ordinal);
        Assert.Contains("\n| App | ", output, StringComparison.Ordinal);
        Assert.DoesNotContain("\n| Lib | ", output, StringComparison.Ordinal);
        Assert.DoesNotContain("by manifest module", output, StringComparison.Ordinal);
        Assert.DoesNotContain("```mermaid", output, StringComparison.Ordinal);
        Assert.DoesNotContain("### Debt edges", output, StringComparison.Ordinal);
        Assert.Contains("### LCOM4", output, StringComparison.Ordinal);
        Assert.Contains(ReportFixtures.CouplingTop, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_AToolProblemHasNoSectionsAsync()
    {
        using TempDirectory directory = new();
        string solution = await ReportFixtures.CouplingRepositoryAsync(directory, ReportFixtures.Clean, git: true, Token);
        File.Delete(directory.Combine("architecture.yaml"));

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.DoesNotContain(Heading, run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("### ", run.Output, StringComparison.Ordinal);
    }

    // A workspace warning (SY-LOAD-WARN) cannot be provoked on an offline fixture (the workspace loads what a project references),
    // so the composition CheckCommand writes is done here: the Markdown report with a note, then the sections that share its heading.
    [Fact]
    public void Sections_AfterAReportThatAlreadyHasTheReportOnlyHeadingDoNotRepeatIt()
    {
        Finding note = new("SY-LOAD-WARN", "note", "a warning", string.Empty, 0, 0, 0, 0, [], []);
        CheckReport report = new(CheckStatus.Clean, 0, [new RuleInfo("SY-LOAD-WARN", "load warning", FullDescription: null, HelpUri: null, Why: null, Do: null, Not: null)], [note], [], []);
        string markdown = MarkdownReport.Render(report, "/work", toolName: "sy11a-arch");
        UseBasedMetrics.Report metrics = new([], []);

        string withNote = markdown + ArchReportSections.RenderFull(moduleDiagram: null, [], metrics, [], lcom4Trimmed: 0, ReportHarness.NoCoupling, couplingGitUnavailable: false, notesHeadingAlreadyEmitted: true);
        string withoutNote = ArchReportSections.RenderFull(moduleDiagram: null, [], metrics, [], lcom4Trimmed: 0, ReportHarness.NoCoupling, couplingGitUnavailable: false, notesHeadingAlreadyEmitted: false);

        Assert.Equal(1, Count(withNote, Heading));
        Assert.Contains("### Change coupling (code-maat)", withNote, StringComparison.Ordinal);
        Assert.Equal(1, Count(withoutNote, Heading));
    }

    [Fact]
    public void Debt_AValueWithANewlineAControlAndABidiCharacterStaysOnItsOwnLineCleaned()
    {
        DebtEntry entry = new("Core" + Hostile, "Extras" + Hostile, "why" + Hostile, StillOccurs: true);

        string sections = ArchReportSections.RenderFull(moduleDiagram: null, [entry], new UseBasedMetrics.Report([], []), [], lcom4Trimmed: 0, ReportHarness.NoCoupling, couplingGitUnavailable: false, notesHeadingAlreadyEmitted: false);

        string[] lines = sections.ReplaceLineEndings("\n").Split('\n');
        Assert.Contains($"- Core{CleanedHostile} -> Extras{CleanedHostile}: why{CleanedHostile} (still occurs)", lines, StringComparer.Ordinal);
        Assert.DoesNotContain(lines, line => line.StartsWith("- FORGED", StringComparison.Ordinal));
    }
}
