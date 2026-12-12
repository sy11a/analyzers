using System.Globalization;

namespace Sy11a.Test.Tests;

public sealed class ReportSectionsTests
{
    private const string Hostile = "\n- FORGED\u001b\u202eb";

    private static TestPyramid SamplePyramid()
    {
        return TestPyramid.Compute(
            [.. Enumerable.Repeat("small", 120), .. Enumerable.Repeat("medium", 40), .. Enumerable.Repeat("large", 16)]);
    }

    private static TimedTest Timed(string name, string project, double seconds)
        => new(name, project, "medium", TimeSpan.FromSeconds(seconds));

    private static ProjectRunRow RunRow(string path, double seconds, int limitMinutes = 5, string tier = "medium")
        => new(path, tier, TimeSpan.FromSeconds(seconds), limitMinutes);

    private static string Render(
        IReadOnlyList<ProjectRunRow> runs,
        IReadOnlyList<TimedTest> slowest,
        string smallCandidates = "")
        => ReportSections.Render(SamplePyramid(), runs, slowest, "full", 1, smallCandidates);

    [Fact]
    public void Render_ProducesTheExactMarkdown_ForTheSampleData()
    {
        string markdown = ReportSections.Render(
            SamplePyramid(),
            [RunRow("src/A.Tests/A.Tests.csproj", 30)],
            [Timed("Ns.C.M(x: 1)", "src/A.Tests/A.Tests.csproj", 12.34)],
            "affected",
            3,
            string.Empty);

        const string Expected = """

            ## Test pyramid (report only)
            Scope: the 3 test project(s) this affected run executed.

            | Tier | Tests | Share | Target |
            |---|---|---|---|
            | small | 120 | 68.2% | 70% |
            | medium | 40 | 22.7% | 20% |
            | large | 16 | 9.1% | 10% |

            ## Project runs (report only)

            | Project | Tier | Run time | Share of tier limit |
            |---|---|---|---|
            | src/A.Tests/A.Tests.csproj | medium | 30.00 s | 10.0% |

            ## Slowest tests (report only)

            | Test | Project | Tier | Duration |
            |---|---|---|---|
            | Ns.C.M(x: 1) | src/A.Tests/A.Tests.csproj | medium | 12.34 s |

            """;
        Assert.Equal(Expected.ReplaceLineEndings(Environment.NewLine), markdown);
    }

    [Fact]
    public void Render_ShowsTheWallTimeOfTheRunAboveTheProjectRuns_AndNothingWithoutIt()
    {
        string with = ReportSections.Render(
            SamplePyramid(), [RunRow("p", 30), RunRow("q", 20)], [], "full", 2, string.Empty, TimeSpan.FromSeconds(31.5));
        string without = Render([RunRow("p", 30)], []);

        int heading = with.IndexOf("## Project runs (report only)", StringComparison.Ordinal);
        int wall = with.IndexOf("Wall time of the run: 31.50 s.", StringComparison.Ordinal);
        int table = with.IndexOf("| Project | Tier |", StringComparison.Ordinal);
        Assert.True(heading >= 0 && heading < wall && wall < table, "the wall time stands between the heading and the table");
        Assert.DoesNotContain("Wall time", without, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_PrintsDashShares_ForATotalOfZero()
    {
        string markdown = ReportSections.Render(TestPyramid.Compute([]), [], [], "full", 0, string.Empty);

        Assert.Contains("| small | 0 | - | 70% |", markdown, StringComparison.Ordinal);
        Assert.Contains("| medium | 0 | - | 20% |", markdown, StringComparison.Ordinal);
        Assert.Contains("| large | 0 | - | 10% |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_SaysNoDurationsWereRecorded_WithoutTimedTests()
    {
        string markdown = ReportSections.Render(SamplePyramid(), [], [], "full", 1, string.Empty);

        Assert.Contains("No test durations were recorded.", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("| Test | Project |", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Render_PrintsDash_ForTheShareOfTheTierLimit_WhenTheLimitIsNotPositive(int minutes)
    {
        string markdown = Render([RunRow("p", 2, minutes)], []);

        Assert.Contains("| p | medium | 2.00 s | - |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_ShowsMoreThanAHundredPercent_ForARunOverItsTierLimit()
    {
        string markdown = Render([RunRow("p", 90, limitMinutes: 1, tier: "small")], []);

        Assert.Contains("| p | small | 90.00 s | 150.0% |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_PrintsNoSlowestTestShare_AndNoShareColumn()
    {
        string markdown = Render([RunRow("p", 30)], [Timed("T", "p", 12)]);

        Assert.Contains("| T | p | medium | 12.00 s |" + Environment.NewLine, markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Share of tier timeout", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_ListsTheProjectRunsInTheGivenOrder()
    {
        string markdown = Render([RunRow("second", 9), RunRow("first", 1)], []);

        Assert.True(
            markdown.IndexOf("| second |", StringComparison.Ordinal) < markdown.IndexOf("| first |", StringComparison.Ordinal));
    }

    [Fact]
    public void Render_KeepsTheProjectRunsHeader_WithoutAnyRun()
    {
        string markdown = Render([], []);

        Assert.Contains("| Project | Tier | Run time | Share of tier limit |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_EscapesPipes_AndFlattensLineBreaks()
    {
        string markdown = ReportSections.Render(
            SamplePyramid(),
            [RunRow("src/r|s/R.csproj", 1)],
            [Timed("a|b\r\nc\nd", "src/x|y/P.csproj", 1)],
            "full",
            1,
            string.Empty);

        Assert.Contains("| a\\|b  c d | src/x\\|y/P.csproj | medium |", markdown, StringComparison.Ordinal);
        Assert.Contains("| src/r\\|s/R.csproj | medium |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_IsTheSameUnderGermanCulture_AsUnderTheInvariantCulture()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            string invariant = ReportSections.Render(SamplePyramid(), [RunRow("p", 12.34)], [Timed("T", "p", 12.34)], "full", 2, string.Empty);

            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            string german = ReportSections.Render(SamplePyramid(), [RunRow("p", 12.34)], [Timed("T", "p", 12.34)], "full", 2, string.Empty);

            Assert.Equal(invariant, german);
            Assert.Contains("12.34 s", german, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Render_SkipsARowWithoutADuration()
    {
        TimedTest untimed = new("Untimed", "p", "small", Duration: null);

        string markdown = ReportSections.Render(SamplePyramid(), [], [untimed, Timed("Timed", "p", 1)], "full", 1, string.Empty);

        Assert.DoesNotContain("Untimed", markdown, StringComparison.Ordinal);
        Assert.Contains("| Timed |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_PutsTheSmallCandidatesBetweenThePyramidAndTheProjectRuns_WithOneBlankLineOnEachSide()
    {
        string nl = Environment.NewLine;
        string section = $"{nl}## Small candidates (report only){nl}Body{nl}";

        string markdown = ReportSections.Render(SamplePyramid(), [RunRow("p", 1)], [Timed("T", "p", 1)], "full", 1, section);

        Assert.Contains(
            $"| large | 16 | 9.1% | 10% |{nl}{nl}## Small candidates (report only){nl}Body{nl}{nl}## Project runs (report only){nl}",
            markdown,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Render_WithAnEmptySmallCandidatesString_HasNoGapBetweenThePyramidAndTheProjectRunsBeyondOneBlankLine()
    {
        string nl = Environment.NewLine;

        string markdown = ReportSections.Render(SamplePyramid(), [RunRow("p", 1)], [Timed("T", "p", 1)], "full", 1, string.Empty);

        Assert.Contains($"| large | 16 | 9.1% | 10% |{nl}{nl}## Project runs (report only){nl}", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Small candidates", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_PutsTheProjectRunsBetweenTheSmallCandidatesAndTheSlowestTests()
    {
        string nl = Environment.NewLine;

        string markdown = Render([RunRow("p", 1)], [Timed("T", "p", 1)], $"{nl}## Small candidates (report only){nl}Body{nl}");

        Assert.Contains(
            $"Body{nl}{nl}## Project runs (report only){nl}{nl}| Project | Tier | Run time | Share of tier limit |{nl}|---|---|---|---|{nl}| p | medium | 1.00 s | 0.3% |{nl}{nl}## Slowest tests (report only){nl}",
            markdown,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Render_ACellWithANewlineAControlAndABidiCharacterStaysOnItsOwnLineCleaned()
    {
        string markdown = Render(
            [RunRow("p" + Hostile, 30, tier: "t" + Hostile)],
            [new TimedTest("n" + Hostile, "p" + Hostile, "t" + Hostile, TimeSpan.FromSeconds(1))])
            .ReplaceLineEndings("\n");

        Assert.Contains("\n| p - FORGED??b | t - FORGED??b | 30.00 s | 10.0% |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("\n| n - FORGED??b | p - FORGED??b | t - FORGED??b | 1.00 s |\n", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("\n- FORGED", markdown, StringComparison.Ordinal);
    }
}
