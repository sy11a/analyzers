using System.Globalization;

namespace Sy11a.Test.Tests;

public sealed class SmallCandidatesSectionTests
{
    private const string Summary = "Test classes in the medium and large test projects of this run that use no symbol from the small tier's banned list, counting their own helpers:";

    private const string Hostile = "\n- FORGED\u001b\u202eb";

    private static SmallCandidateProject Project(string path, string tier, int testClassCount, params SmallCandidate[] candidates)
        => new(path, tier, new SmallCandidateScan(testClassCount, candidates));

    private static SmallCandidate Candidate(string name, int tests) => new(name, "tests/X.cs", 1, tests);

    private static string Nl(string text) => text.ReplaceLineEndings(Environment.NewLine);

    [Fact]
    public void Render_ProducesTheExactMarkdown_ForTheExample()
    {
        string markdown = SmallCandidatesSection.Render(
            [
                Project("src/A.Tests/A.Tests.csproj", "medium", 25, Candidate("Ns.FooTests", 12), Candidate("Ns.BarTests", 3)),
                Project("src/C.Tests/C.Tests.csproj", "large", 15, Candidate("Ns.BazTests", 1)),
            ],
            ["src/B.Tests/B.Tests.csproj"]);

        string expected = Nl($"""

            ## Small candidates (report only)
            {Summary} 3 of 40 (7.5%).

            | Class | Project | Tier | Tests |
            |---|---|---|---|
            | Ns.BarTests | src/A.Tests/A.Tests.csproj | medium | 3 |
            | Ns.FooTests | src/A.Tests/A.Tests.csproj | medium | 12 |
            | Ns.BazTests | src/C.Tests/C.Tests.csproj | large | 1 |

            Not analysed (no compiler evidence): src/B.Tests/B.Tests.csproj

            """);
        Assert.Equal(expected, markdown);
    }

    [Fact]
    public void Render_SaysNoTestClass_WithoutATable_WhenThereIsNone()
    {
        string markdown = SmallCandidatesSection.Render([Project("p", "medium", 0)], []);

        Assert.Equal(Nl("""

            ## Small candidates (report only)
            No test class in a medium or large test project of this run.

            """), markdown);
    }

    [Fact]
    public void Render_SaysNoTestClass_AndListsTheNotAnalysedProjectsSorted()
    {
        string markdown = SmallCandidatesSection.Render([], ["src/B/B.csproj", "src/A/A.csproj"]);

        Assert.Equal(Nl("""

            ## Small candidates (report only)
            No test class in a medium or large test project of this run.

            Not analysed (no compiler evidence): src/A/A.csproj, src/B/B.csproj

            """), markdown);
    }

    [Fact]
    public void Render_PrintsTheSummaryWithoutATable_WhenNoClassIsACandidate()
    {
        string markdown = SmallCandidatesSection.Render([Project("p", "medium", 5)], []);

        Assert.Equal(Nl($"""

            ## Small candidates (report only)
            {Summary} 0 of 5 (0.0%).

            """), markdown);
    }

    [Fact]
    public void Render_PrintsTheSummaryWithoutATable_AndTheNotAnalysedLine_WhenNoClassIsACandidate()
    {
        string markdown = SmallCandidatesSection.Render([Project("p", "medium", 5)], ["q"]);

        Assert.Equal(Nl($"""

            ## Small candidates (report only)
            {Summary} 0 of 5 (0.0%).

            Not analysed (no compiler evidence): q

            """), markdown);
    }

    [Fact]
    public void Render_OrdersRowsByProject_ThenByClass()
    {
        string markdown = SmallCandidatesSection.Render(
            [
                Project("src/Z/Z.csproj", "large", 2, Candidate("Ns.A", 1)),
                Project("src/A/A.csproj", "medium", 3, Candidate("Ns.C", 1), Candidate("Ns.B", 1)),
            ],
            []);

        string[] rows = [.. markdown.Split(Environment.NewLine).Where(static l => l.StartsWith("| Ns.", StringComparison.Ordinal))];
        Assert.Equal(
            [
                "| Ns.B | src/A/A.csproj | medium | 1 |",
                "| Ns.C | src/A/A.csproj | medium | 1 |",
                "| Ns.A | src/Z/Z.csproj | large | 1 |",
            ],
            rows);
    }

    [Fact]
    public void Render_EscapesPipesInEveryCell()
    {
        string markdown = SmallCandidatesSection.Render([Project("src/a|b/P.csproj", "me|dium", 1, Candidate("Ns.A|B", 2))], []);

        Assert.Contains("| Ns.A\\|B | src/a\\|b/P.csproj | me\\|dium | 2 |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_IsTheSameUnderGermanCulture_AsUnderTheInvariantCulture()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            SmallCandidateProject[] projects = [Project("p", "medium", 3, Candidate("Ns.A", 1500))];

            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            string invariant = SmallCandidatesSection.Render(projects, []);

            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            string german = SmallCandidatesSection.Render(projects, []);

            Assert.Equal(invariant, german);
            Assert.Contains("1 of 3 (33.3%)", german, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Render_ANameWithANewlineAControlAndABidiCharacterStaysOnItsOwnLineCleaned()
    {
        string markdown = SmallCandidatesSection.Render(
            [Project("p" + Hostile, "t" + Hostile, 1, Candidate("Ns.A" + Hostile, 2))],
            ["np" + Hostile]);

        string[] lines = markdown.ReplaceLineEndings("\n").Split('\n');
        Assert.Contains("| Ns.A - FORGED??b | p - FORGED??b | t - FORGED??b | 2 |", lines, StringComparer.Ordinal);
        Assert.Contains("Not analysed (no compiler evidence): np?- FORGED??b", lines, StringComparer.Ordinal);
        Assert.DoesNotContain(lines, line => line.StartsWith("- FORGED", StringComparison.Ordinal));
    }
}
