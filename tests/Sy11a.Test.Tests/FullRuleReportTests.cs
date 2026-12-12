using System.Globalization;
using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class FullRuleReportTests : IDisposable
{
    private readonly FullScenario _world = new();

    public void Dispose() => _world.Dispose();

    private string Render()
    {
        _world.WriteFacts();
        return _world.Render(TestContext.Current.CancellationToken);
    }

    private static string[] Lines(string markdown) => markdown.Split('\n', StringSplitOptions.TrimEntries);

    private static string[] Rows(string markdown, string section)
    {
        string[] lines = Lines(markdown);
        int start = Array.IndexOf(lines, "### " + section);
        Assert.True(start >= 0, "no section " + section);
        return [.. lines.Skip(start + 1).TakeWhile(static l => !l.StartsWith("### ", StringComparison.Ordinal))
            .Where(static l => l.StartsWith("| src/", StringComparison.Ordinal)),
        ];
    }

    private static string[] Body(string markdown, string section)
    {
        string[] lines = Lines(markdown);
        int start = Array.IndexOf(lines, "### " + section);
        Assert.True(start >= 0, "no section " + section);
        return [.. lines.Skip(start + 1).TakeWhile(static l => !l.StartsWith("### ", StringComparison.Ordinal))
            .Where(static l => l.Length > 0),
        ];
    }

    [Fact]
    public void FullRuleInputsThatCannotBeRead_StayInTheSection_AsThreeNonesAndAToolProblem()
    {
        string markdown = _world.Render(TestContext.Current.CancellationToken);

        Assert.Equal(["None."], Body(markdown, "R-080"));
        Assert.Equal(["None."], Body(markdown, "R-081"));
        Assert.Equal("None.", Body(markdown, "R-082")[0]);
        string problem = Assert.Single(Lines(markdown), static l => l.StartsWith("- SYT-RUN: ", StringComparison.Ordinal));
        Assert.StartsWith("- SYT-RUN: could not read full rule inputs: ", problem, StringComparison.Ordinal);
    }

    private string RenderNoBuild(bool noBuild)
    {
        _world.WriteFacts();
        return BuildWith(noBuild, tiers: null, tierFilterExcludesProjects: false);
    }

    private string BuildWith(bool noBuild, TestTierFilter? tiers, bool tierFilterExcludesProjects)
    {
        return FullRuleReport.Build(
            _world.TestProjects(), _world.Runs(), _world.Evidence(), _world.Graph(), _world.Temp.Path, _world.Repo.Path,
            noBuild, tiers, tierFilterExcludesProjects, TestContext.Current.CancellationToken);
    }

    private void AddRiskySourcesWithCoverage(params string[] names)
    {
        foreach (string name in names)
        {
            _world.AddRiskySource(name);
        }

        _world.WriteCoverageReport();
    }

    private static void AssertNoTableOrCount(string markdown)
    {
        Assert.DoesNotContain("| Path |", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Showing", markdown, StringComparison.Ordinal);
    }

    private const string NoBuildNote = "Not checked: no build evidence under --no-build; the full affected run checks them.";
    private const string PartialFilterNote = "Not checked: measured on small, medium only; the full-tier run checks them.";

    // The risky sources would give R-080 and R-082 rows if the production judged the rules: the sections must instead
    // show the exact Not checked line and not one row for a rule that was not measured.
    [Fact]
    public void FullNoBuild_TheR081AndR082BodiesAreNotChecked_WithTheExactText_AndNoRowsAreJudged()
    {
        AddRiskySourcesWithCoverage("a.cs", "b.cs");

        string markdown = RenderNoBuild(noBuild: true);

        Assert.Equal([NoBuildNote], Body(markdown, "R-080"));
        Assert.Equal([NoBuildNote], Body(markdown, "R-081"));
        Assert.Equal([NoBuildNote], Body(markdown, "R-082"));
        AssertNoTableOrCount(markdown);
        Assert.DoesNotContain("None.", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("cyclomatic complexity", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void FullPartialFilterThatExcludedAProject_TheR081AndR082BodiesAreNotChecked_WithTheExactText_AndR080KeepsItsRows()
    {
        _world.AddRiskySource("a.cs");
        _world.AddRiskySource("b.cs");
        _world.WriteCoverageReport();
        _world.WriteFacts();

        string markdown = BuildWith(noBuild: false, TierFilterAndNoBuildTests.ParseFilter("small,medium"), tierFilterExcludesProjects: true);

        Assert.Equal([PartialFilterNote], Body(markdown, "R-081"));
        Assert.Equal([PartialFilterNote], Body(markdown, "R-082"));
        Assert.Empty(Rows(markdown, "R-081"));
        Assert.Empty(Rows(markdown, "R-082"));
        Assert.Equal(2, Rows(markdown, "R-080").Length);
        Assert.DoesNotContain("cyclomatic complexity", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Not checked: no build evidence", markdown, StringComparison.Ordinal);
    }

    // A partial list that left nothing out measured everything: the bodies are judged and carry no Not checked line.
    [Fact]
    public void FullPartialFilterThatExcludedNothing_TheBodiesAreJudged_AndNeverSayNotChecked()
    {
        _world.AddRiskySource("a.cs");
        _world.WriteCoverageReport();
        _world.WriteFacts();

        string markdown = BuildWith(noBuild: false, TierFilterAndNoBuildTests.ParseFilter("small,medium"), tierFilterExcludesProjects: false);

        _ = Assert.Single(Rows(markdown, "R-082"));
        Assert.DoesNotContain("Not checked", markdown, StringComparison.Ordinal);
    }

    // #1079: under --full --no-build the R-080 table says it is not checked (never "None."), with the no-build reason.
    [Fact]
    public void FullNoBuild_TheR080TableSaysNotChecked_WithTheNoBuildReason_AndNeverNone()
    {
        _world.AddRiskySource("a.cs");
        _world.WriteCoverageReport();

        string markdown = RenderNoBuild(noBuild: true);

        Assert.Equal(
            ["Not checked: no build evidence under --no-build; the full affected run checks them."],
            Body(markdown, "R-080"));
        Assert.Empty(Rows(markdown, "R-080"));
        Assert.DoesNotContain("None.", Body(markdown, "R-080"), StringComparer.Ordinal);
    }

    // The same pin on the inputs that cannot be read: the no-build text still replaces "None.".
    [Fact]
    public void FullNoBuild_WithoutReadableInputs_TheR080TableStillSaysNotChecked()
    {
        string markdown = _world.Render(TestContext.Current.CancellationToken);
        Assert.Equal(["None."], Body(markdown, "R-080"));

        string noBuild = BuildWith(noBuild: true, tiers: null, tierFilterExcludesProjects: false);

        string only = Assert.Single(Body(noBuild, "R-080"));
        Assert.StartsWith("Not checked: ", only, StringComparison.Ordinal);
        Assert.Contains("no build evidence under --no-build", only, StringComparison.Ordinal);
    }

    // The affected-mode-style behavior of the built full run is unchanged: R-080 keeps its finding rows.
    [Fact]
    public void FullWithBuild_TheR080TableKeepsItsRows_AndNeverSaysNotChecked()
    {
        _world.AddRiskySource("a.cs");
        _world.WriteCoverageReport();

        string markdown = RenderNoBuild(noBuild: false);

        _ = Assert.Single(Rows(markdown, "R-080"));
        Assert.DoesNotContain("Not checked", markdown, StringComparison.Ordinal);
    }

    // Writes the final report of the given mode with only a Not-checked section; returns the console text and the SARIF path.
    internal static string WriteReportCapturingStdout(string mode, IReadOnlyList<NotCheckedRule> notChecked, TempDirectory repo, out string sarifPath)
    {
        sarifPath = repo.Combine("out", "check.sarif");
        TextWriter originalOut = Console.Out;
        using StringWriter stdout = new();
        Console.SetOut(stdout);
        try
        {
            _ = CheckReportWriter.WriteFinalReport(
                mode, changeSet: null, fullReason: null, selectedRunProjects: [], findings: [], problems: [],
                nothingAffected: false, buildSeconds: null, sarifPath, repo.Path, string.Empty, otherConfigurations: null,
                new CheckReportSections(Settings: null, NotChecked: notChecked, Advisory: null));
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        return stdout.ToString();
    }

    // #1079: the `## Not checked` section of the written report carries SYT-COVERAGE with the no-build reason.
    [Fact]
    public void FullNoBuild_TheNotCheckedSectionOfTheReportCarriesSytCoverageWithTheNoBuildReason()
    {
        using TempDirectory repo = new();

        string text = WriteReportCapturingStdout(
            "full", [new NotCheckedRule("SYT-COVERAGE", MethodRiskReport.NoBuildReason)], repo, out _);
        int section = text.IndexOf("## Not checked", StringComparison.Ordinal);
        Assert.True(section >= 0, text);
        string tail = text[section..];
        Assert.Contains("SYT-COVERAGE", tail, StringComparison.Ordinal);
        Assert.Contains("no build evidence under --no-build", tail, StringComparison.Ordinal);
    }

    [Fact]
    public void NoTestProjectRan_RendersNothing()
    {
        _world.WriteFacts();

        string markdown = FullRuleReport.Build(
            _world.TestProjects(), [], _world.Evidence(), _world.Graph(), _world.Temp.Path, _world.Repo.Path,
            noBuild: false, tiers: null, tierFilterExcludesProjects: false, TestContext.Current.CancellationToken);

        Assert.Equal(string.Empty, markdown);
    }

    [Fact]
    public void HeadingExplanationAndOneSubsectionPerRule_InOrder_AndNoneWhenTheRuleFlagsNothing()
    {
        string markdown = Render();

        string[] lines = Lines(markdown);
        int heading = Array.IndexOf(lines, "## R-080 to R-082 over all code (report only)");
        Assert.True(heading >= 0, markdown);
        Assert.Equal(
            "Old violations in untouched code, surfaced for review and the nightly report. Never a gate failure.",
            lines[heading + 1]);
        int r80 = Array.IndexOf(lines, "### R-080");
        int r81 = Array.IndexOf(lines, "### R-081");
        int r82 = Array.IndexOf(lines, "### R-082");
        Assert.True(heading < r80 && r80 < r81 && r81 < r82, markdown);
        Assert.Equal(["None."], Body(markdown, "R-080"));
        Assert.Equal(["None."], Body(markdown, "R-081"));
        Assert.Equal(["None."], Body(markdown, "R-082"));
        AssertNoTableOrCount(markdown);
        Assert.DoesNotContain("Tool problems", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Findings_AreListedPerRule_SortedByPath_AndTheR082ErrorIsNotLabelledReportOnly()
    {
        AddRiskySourcesWithCoverage("c.cs", "a.cs", "b.cs");

        string markdown = Render();

        string[] coverage = Rows(markdown, "R-080");
        Assert.Equal(3, coverage.Length);
        Assert.StartsWith("| src/A/a.cs |", coverage[0], StringComparison.Ordinal);
        Assert.StartsWith("| src/A/b.cs |", coverage[1], StringComparison.Ordinal);
        Assert.StartsWith("| src/A/c.cs |", coverage[2], StringComparison.Ordinal);
        string[] complex = Rows(markdown, "R-082");
        Assert.Equal(3, complex.Length);
        Assert.All(complex, static r => Assert.Contains("cyclomatic complexity 10", r, StringComparison.Ordinal));
        Assert.All(complex, static r => Assert.DoesNotContain("report only", r, StringComparison.Ordinal));
        Assert.Contains("Showing 3 of 3.", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void ARuleWithMoreFindingsThanTheCap_ListsTheCapAndSaysShowingNOfM()
    {
        const int total = TestPolicy.FullRuleReportCount + 2;
        for (int i = 0; i < total; i++)
        {
            _world.AddRiskySource(string.Create(CultureInfo.InvariantCulture, $"f{i:D2}.cs"));
        }

        _world.WriteCoverageReport();

        string markdown = Render();

        Assert.Equal(TestPolicy.FullRuleReportCount, Rows(markdown, "R-080").Length);
        Assert.Equal(TestPolicy.FullRuleReportCount, Rows(markdown, "R-082").Length);
        string expected = string.Create(CultureInfo.InvariantCulture, $"Showing {TestPolicy.FullRuleReportCount} of {total}.");
        Assert.Contains(expected, markdown, StringComparison.Ordinal);
        Assert.Contains("src/A/f00.cs", markdown, StringComparison.Ordinal);
        string[] rows = Rows(markdown, "R-080");
        Assert.StartsWith(string.Create(CultureInfo.InvariantCulture, $"| src/A/f{TestPolicy.FullRuleReportCount - 1:D2}.cs |"), rows[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(string.Create(CultureInfo.InvariantCulture, $"src/A/f{total - 1:D2}.cs"), markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void AProjectNoSmallTestReferences_ListsTheR082NoteWithItsReportOnlySuffix()
    {
        _world.TestProjectReferencesA = false;
        _world.AddRiskySource("a.cs");
        _world.WriteCoverageReport();

        string markdown = Render();

        string row = Assert.Single(Rows(markdown, "R-082"));
        Assert.Contains("report only: no small test project references", row, StringComparison.Ordinal);
    }

    [Fact]
    public void ToolProblemsOfThePass_AreListedAsDashLines()
    {
        _world.AddRiskySource("a.cs");
        _world.WriteCoverageReport("<coverage><sources>");

        string markdown = Render();

        string[] lines = Lines(markdown);
        Assert.Contains("Tool problems of this pass:", lines, StringComparer.Ordinal);
        string problem = Assert.Single(lines, static l => l.StartsWith("- SYT-RUN: ", StringComparison.Ordinal));
        Assert.Contains("coverage.cobertura.1.xml", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void APipeInAPath_IsEscapedInTheCell()
    {
        _world.AddRiskySource("we|ird.cs");
        _world.WriteCoverageReport();

        string markdown = Render();

        Assert.Contains("| src/A/we\\|ird.cs |", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("we|ird", markdown.Replace("we\\|ird", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void TheOutput_IsTheSameUnderACommaDecimalCulture_AndOnASecondRender()
    {
        _world.AddRiskySource("a.cs");
        _world.AddRiskySource("b.cs");
        _world.WriteCoverageReport();
        string first = Render();
        string second = Render();

        CultureInfo previous = CultureInfo.CurrentCulture;
        string german;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            german = Render();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }

        Assert.Equal(first, second);
        Assert.Equal(first, german);
        Assert.Contains("0.0%", first, StringComparison.Ordinal);
    }
}
