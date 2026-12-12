using System.Globalization;
using Sy11a.Gate;

namespace Sy11a.Test.Tests;

public sealed class MethodRiskEvaluatorTests
{
    private const string Path = "src/A.cs";

    private static FileCoverage Coverage(string path, (int Line, int Hits)[] lines, (int Line, int Covered, int Total)[] branches)
    {
        Dictionary<string, Dictionary<int, int>> files = new(StringComparer.Ordinal)
        {
            [path] = lines.ToDictionary(static l => l.Line, static l => l.Hits),
        };
        Dictionary<string, Dictionary<int, BranchCount>> branchMap = new(StringComparer.Ordinal)
        {
            [path] = branches.ToDictionary(static b => b.Line, static b => new BranchCount(b.Covered, b.Total)),
        };
        return new FileCoverage(files, branchMap);
    }

    private static FileCoverage Empty() => new(new Dictionary<string, Dictionary<int, int>>(StringComparer.Ordinal));

    private static MethodRiskInput Input(int cc, string path = Path, string name = "N.M()", int line = 9, bool smallTested = true)
        => new(new ChangedMethod(path, name, line, 10, 13, cc), smallTested, "Lib");

    private static List<Finding> Evaluate(MethodRiskInput input, FileCoverage all, FileCoverage? small = null)
        => MethodRiskEvaluator.Evaluate([input], all, small ?? Empty());

    private static FileCoverage Quarter() => Coverage(Path, [(10, 1), (11, 1), (12, 1), (13, 0)], []);

    [Fact]
    public void Crap_HasTheExactMessage_AndRoundsTheMidpointAwayFromZero()
    {
        // cc 28, 3 of 4 lines covered: 784 / 64 + 28 = 40.25, which displays as 40.3.
        Finding finding = Assert.Single(Evaluate(Input(28), Quarter()));

        Assert.Equal("SYT-CRAP", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal(Path, finding.Path);
        Assert.Equal(9, finding.StartLine);
        Assert.Equal(
            "CRAP of N.M() is 40.3, above the threshold of 30 (cyclomatic complexity 28, line coverage 75.0% from all tiers)",
            finding.Message);
    }

    [Fact]
    public void Crap_OfExactlyThirty_GivesNoFinding_AndAboveGivesOne()
    {
        FileCoverage uncovered = Coverage(Path, [(10, 0), (11, 0)], []);

        Assert.Empty(Evaluate(Input(5), uncovered));
        Assert.Contains("is 42.0,", Assert.Single(Evaluate(Input(6), uncovered)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Crap_WithoutACoverageEntryOrWithoutBodyLines_GivesNoFinding()
    {
        Assert.Empty(Evaluate(Input(28), Coverage("src/Other.cs", [(10, 0)], [])));
        Assert.Empty(Evaluate(Input(28), Coverage(Path, [(1, 0), (99, 0)], [])));
    }

    [Fact]
    public void Complex_BelowHalfOfTheBranches_GivesAFindingWithTheRoundedPercentageAndCounts()
    {
        FileCoverage all = Coverage(Path, [], [(10, 2, 4), (12, 1, 2)]);
        FileCoverage small = Coverage(Path, [], [(10, 1, 4), (12, 1, 2)]);

        Finding finding = Assert.Single(Evaluate(Input(10), all, small));

        Assert.Equal("SYT-COMPLEX", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal(
            "N.M() has cyclomatic complexity 10 (at least 10) and small tests cover 33.3% of its branches (2/6), below 50%",
            finding.Message);
        Assert.DoesNotContain("report only", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Complex_WithoutASmallTestedProject_AppendsTheReportOnlySuffix()
    {
        FileCoverage all = Coverage(Path, [], [(10, 2, 4)]);

        Finding finding = Assert.Single(Evaluate(Input(10, smallTested: false), all));

        Assert.Equal("note", finding.Level);
        Assert.EndsWith(
            "(0/4), below 50%; report only: no small test project references Lib",
            finding.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Complex_CapsTheSmallCoveredCountPerLineAtTheAllTiersTotal()
    {
        FileCoverage all = Coverage(Path, [], [(10, 2, 2), (11, 2, 2), (12, 2, 2)]);
        FileCoverage small = Coverage(Path, [], [(10, 9, 9)]);

        Finding finding = Assert.Single(Evaluate(Input(10), all, small));

        Assert.Contains("(2/6)", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Complex_RoundsTheMidpointAwayFromZero()
    {
        FileCoverage all = Coverage(Path, [], [(10, 1, 16)]);
        FileCoverage small = Coverage(Path, [], [(10, 1, 16)]);

        Finding finding = Assert.Single(Evaluate(Input(10), all, small));

        Assert.Contains("cover 6.3% of its branches (1/16)", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Complex_AtExactlyHalf_OrWithNoBranches_OrBelowTheThreshold_GivesNoFinding()
    {
        FileCoverage half = Coverage(Path, [], [(10, 1, 2)]);

        Assert.Empty(Evaluate(Input(10), half, half));
        Assert.Empty(Evaluate(Input(10), Coverage(Path, [], [(50, 0, 2)])));
        Assert.Empty(Evaluate(Input(10), Empty()));
        Assert.Empty(Evaluate(Input(9), Coverage(Path, [], [(10, 0, 4)])));
    }

    [Fact]
    public void Findings_AreOrderedByPathThenLineThenRuleIdThenName()
    {
        FileCoverage all = Coverage(Path, [(10, 0), (11, 0)], [(10, 0, 4)]);
        FileCoverage other = Coverage("src/B.cs", [(10, 0), (11, 0)], [(10, 0, 4)]);
        FileCoverage merged = FileCoverage.Merge([all, other]);
        List<MethodRiskInput> inputs =
        [
            Input(12, "src/B.cs", "N.Z()", 5),
            Input(12, Path, "N.Z()", 7),
            Input(12, Path, "N.B()", 5),
            Input(12, Path, "N.A()", 5),
        ];

        List<Finding> findings = MethodRiskEvaluator.Evaluate(inputs, merged, Empty());

        Assert.Equal(
            [
                (Path, 5, "SYT-COMPLEX", "N.A()"),
                (Path, 5, "SYT-COMPLEX", "N.B()"),
                (Path, 5, "SYT-CRAP", "N.A()"),
                (Path, 5, "SYT-CRAP", "N.B()"),
                (Path, 7, "SYT-COMPLEX", "N.Z()"),
                (Path, 7, "SYT-CRAP", "N.Z()"),
                ("src/B.cs", 5, "SYT-COMPLEX", "N.Z()"),
                ("src/B.cs", 5, "SYT-CRAP", "N.Z()"),
            ],
            findings.Select(static f => (f.Path, f.StartLine, f.RuleId, NameOf(f.Message))));
    }

    [Fact]
    public void Output_IsInvariantUnderAGermanCulture()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            Finding crap = Assert.Single(Evaluate(Input(28), Quarter()));
            Finding complex = Assert.Single(Evaluate(Input(10), Coverage(Path, [], [(10, 1, 3)])));

            Assert.Contains("is 40.3,", crap.Message, StringComparison.Ordinal);
            Assert.Contains("75.0%", crap.Message, StringComparison.Ordinal);
            Assert.Contains("cover 0.0% of its branches (0/3)", complex.Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    private static string NameOf(string message)
    {
        int start = message.StartsWith("CRAP of ", StringComparison.Ordinal) ? "CRAP of ".Length : 0;
        int end = message.IndexOf(' ', start, StringComparison.Ordinal);
        return message[start..end];
    }
}
