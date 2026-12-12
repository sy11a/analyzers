using System.Globalization;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Tests;

public sealed class ChangedLinesCoverageTests
{
    private static readonly string[] _libProjects = ["src/Lib", "src/Lib.Tests", "src/Other"];
    private static readonly string[] _libTests = ["src/Lib.Tests"];

    private static ChangedFileLines Ranges(params (int Start, int End)[] ranges)
        => new(WholeFile: false, [.. ranges.Select(static r => new ChangedLineRange(r.Start, r.End))]);

    private static ChangedFileLines Whole() => new(WholeFile: true, []);

    private static ChangedLines Changed(params (string Path, ChangedFileLines Lines)[] entries) => NoRepositoryRoot.Of(entries);

    private static FileCoverage Coverage(params (string Path, (int Line, int Hits)[] Lines)[] files)
    {
        Dictionary<string, Dictionary<int, int>> map = [with(StringComparer.Ordinal)];
        foreach ((string path, (int Line, int Hits)[] lines) in files)
        {
            Dictionary<int, int> inner = [];
            foreach ((int line, int hits) in lines)
            {
                inner[line] = hits;
            }

            map[path] = inner;
        }

        return new FileCoverage(map);
    }

    private static (int Line, int Hits)[] Uniform(int count, int coveredCount)
        => [.. Enumerable.Range(1, count).Select(i => (i, i <= coveredCount ? 1 : 0))];

    private static ChangedLinesCoverageResult Evaluate(FileCoverage coverage, ChangedLines changed)
        => ChangedLinesCoverage.Evaluate(coverage, changed, _libProjects, _libProjects, _libTests);

    [Fact]
    public void OnlyLinesInChangedRangesCount_AndUncoveredLinesAreSortedPerFile()
    {
        FileCoverage coverage = Coverage(
            ("src/Lib/A.cs", [(11, 1), (10, 0), (4, 0), (3, 1), (2, 0), (5, 0), (1, 1)]),
            ("src/Lib/B.cs", [(9, 0), (8, 0)]));
        ChangedLines changed = Changed(
            ("src/Lib/A.cs", Ranges((2, 4), (10, 10))),
            ("src/Lib/B.cs", Ranges((8, 9))));

        ChangedLinesCoverageResult result = Evaluate(coverage, changed);

        Assert.Equal(6, result.Total);
        Assert.Equal(1, result.Covered);
        Assert.Equal(1 * 100.0 / 6, result.Percentage);
        Assert.Equal([2, 4, 10], result.UncoveredLinesByFile["src/Lib/A.cs"]);
        Assert.Equal([8, 9], result.UncoveredLinesByFile["src/Lib/B.cs"]);
        Assert.Empty(result.NotMeasuredPaths);
    }

    [Fact]
    public void WholeFileChange_CountsAllExecutableLines()
    {
        FileCoverage coverage = Coverage(("src/Lib/A.cs", [(1, 1), (7, 0), (500, 2), (501, 0)]));

        ChangedLinesCoverageResult result = Evaluate(coverage, Changed(("src/Lib/A.cs", Whole())));

        Assert.Equal(4, result.Total);
        Assert.Equal(2, result.Covered);
        Assert.Equal(50.0, result.Percentage);
        Assert.Equal([7, 501], result.UncoveredLinesByFile["src/Lib/A.cs"]);
    }

    [Fact]
    public void NonCsPaths_AreIgnored()
    {
        FileCoverage coverage = Coverage(("src/Lib/a.txt", [(1, 0)]), ("src/Lib/b.cs.bak", [(1, 0)]));
        ChangedLines changed = Changed(("src/Lib/a.txt", Whole()), ("src/Lib/b.cs.bak", Whole()));

        ChangedLinesCoverageResult result = Evaluate(coverage, changed);

        Assert.Equal(0, result.Total);
        Assert.Empty(result.UncoveredLinesByFile);
        Assert.Empty(result.NotMeasuredPaths);
    }

    [Fact]
    public void PathInATestProject_IsExcluded_WhetherCoveredOrNot()
    {
        FileCoverage coverage = Coverage(("src/Lib.Tests/T.cs", [(1, 0)]), ("src/Lib/A.cs", [(1, 1)]));
        ChangedLines changed = Changed(
            ("src/Lib.Tests/T.cs", Whole()),
            ("src/Lib.Tests/Unloaded.cs", Whole()),
            ("src/Lib/A.cs", Whole()));

        ChangedLinesCoverageResult result = Evaluate(coverage, changed);

        Assert.Equal(1, result.Total);
        Assert.Equal(1, result.Covered);
        Assert.Empty(result.UncoveredLinesByFile);
        Assert.Empty(result.NotMeasuredPaths);
    }

    [Fact]
    public void TestProjectAtTheRepositoryRoot_DoesNotExcludeANestedProductionProject()
    {
        FileCoverage coverage = Coverage(
            ("src/Lib/X.cs", [(1, 0)]),
            ("Root.cs", [(1, 0)]));
        ChangedLines changed = Changed(("src/Lib/X.cs", Whole()), ("Root.cs", Whole()));

        ChangedLinesCoverageResult result = ChangedLinesCoverage.Evaluate(coverage, changed, [string.Empty, "src/Lib"], [string.Empty, "src/Lib"], [string.Empty]);

        Assert.Equal(1, result.Total);
        Assert.Equal(0, result.Covered);
        Assert.Equal(["src/Lib/X.cs"], result.UncoveredLinesByFile.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void ProductionProjectNestedUnderATestProject_IsNotExcluded()
    {
        FileCoverage coverage = Coverage(
            ("tests/Suite/T.cs", [(1, 0)]),
            ("tests/Suite/Helpers/H.cs", [(1, 0)]));
        ChangedLines changed = Changed(("tests/Suite/T.cs", Whole()), ("tests/Suite/Helpers/H.cs", Whole()));

        ChangedLinesCoverageResult result = ChangedLinesCoverage.Evaluate(
            coverage, changed, ["tests/Suite", "tests/Suite/Helpers"], ["tests/Suite", "tests/Suite/Helpers"], ["tests/Suite"]);

        Assert.Equal(1, result.Total);
        Assert.Equal(["tests/Suite/Helpers/H.cs"], result.UncoveredLinesByFile.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void ChangedFileWithoutCoverage_IsListedSortedAndNotCounted_ADeletedFileIsNot()
    {
        FileCoverage coverage = Coverage(("src/Lib/A.cs", [(1, 1)]));
        ChangedLines changed = Changed(
            ("src/Lib/A.cs", Whole()),
            ("src/Other/Z.cs", Ranges((1, 5))),
            ("src/Other/M.cs", Whole()),
            ("src/Other/Gone.cs", Ranges()));

        ChangedLinesCoverageResult result = Evaluate(coverage, changed);

        Assert.Equal(["src/Other/M.cs", "src/Other/Z.cs"], result.NotMeasuredPaths, StringComparer.Ordinal);
        Assert.Equal(1, result.Total);
        Assert.Equal(100.0, result.Percentage);
    }

    [Fact]
    public void ChangedFileWithoutCoverage_InAProjectWithACoveredFile_IsSkippedWithoutNoteOrCount()
    {
        FileCoverage coverage = Coverage(("src/Lib/Other.cs", [(1, 1), (2, 1)]));
        ChangedLines changed = Changed(("src/Lib/Other.cs", Whole()), ("src/Lib/Policy.cs", Whole()));

        ChangedLinesCoverageResult result = Evaluate(coverage, changed);

        Assert.Empty(result.NotMeasuredPaths);
        Assert.Equal(2, result.Total);
        Assert.Equal(2, result.Covered);
        Assert.Empty(result.UncoveredLinesByFile);
        Assert.Empty(result.ToFindings(80));
    }

    [Fact]
    public void ChangedFileWithoutCoverage_WhenOnlyAnotherProjectIsCovered_IsNotMeasured()
    {
        FileCoverage coverage = Coverage(("src/App/Program.cs", [(1, 1)]));
        ChangedLines changed = Changed(("src/Lib/Policy.cs", Whole()));

        ChangedLinesCoverageResult result = ChangedLinesCoverage.Evaluate(
            coverage, changed, ["src/Lib", "src/App"], ["src/Lib", "src/App"], []);

        Assert.Equal(["src/Lib/Policy.cs"], result.NotMeasuredPaths, StringComparer.Ordinal);
        Assert.Equal(0, result.Total);
    }

    [Fact]
    public void NestedProject_TheDeepestOwnerDecidesWhetherAFileIsMeasured()
    {
        string[] projects = ["src/Lib", "src/Lib/Sub"];

        ChangedLinesCoverageResult outerMissing = ChangedLinesCoverage.Evaluate(
            Coverage(("src/Lib/Sub/S.cs", [(1, 1)])),
            Changed(("src/Lib/X.cs", Whole())),
            projects,
            projects,
            []);
        ChangedLinesCoverageResult innerMissing = ChangedLinesCoverage.Evaluate(
            Coverage(("src/Lib/Y.cs", [(1, 1)])),
            Changed(("src/Lib/Sub/Z.cs", Whole())),
            projects,
            projects,
            []);
        ChangedLinesCoverageResult outerSkipped = ChangedLinesCoverage.Evaluate(
            Coverage(("src/Lib/Y.cs", [(1, 1)])),
            Changed(("src/Lib/X.cs", Whole())),
            projects,
            projects,
            []);

        Assert.Equal(["src/Lib/X.cs"], outerMissing.NotMeasuredPaths, StringComparer.Ordinal);
        Assert.Equal(["src/Lib/Sub/Z.cs"], innerMissing.NotMeasuredPaths, StringComparer.Ordinal);
        Assert.Empty(outerSkipped.NotMeasuredPaths);
    }

    [Fact]
    public void ChangedFileOutsideEveryProject_IsNotMeasured_EvenWithCoveragePresent()
    {
        FileCoverage coverage = Coverage(("src/Lib/A.cs", [(1, 1)]));
        ChangedLines changed = Changed(("tools/Script.cs", Whole()));

        ChangedLinesCoverageResult result = Evaluate(coverage, changed);

        Assert.Equal(["tools/Script.cs"], result.NotMeasuredPaths, StringComparer.Ordinal);
        Assert.Equal(0, result.Total);
    }

    [Fact]
    public void ChangedFileOutsideTheSolutionGraph_IsSkipped_WhetherOrNotItHasCoverage()
    {
        string[] projects = ["src/E2E", "src/E2E/fixtures/Gate/src/Lib"];
        string[] solution = ["src/E2E"];
        FileCoverage coverage = Coverage(("src/E2E/fixtures/Gate/src/Lib/Covered.cs", [(1, 0)]));
        ChangedLines changed = Changed(
            ("src/E2E/fixtures/Gate/src/Lib/Covered.cs", Whole()),
            ("src/E2E/fixtures/Gate/src/Lib/Unloaded.cs", Whole()));

        ChangedLinesCoverageResult result = ChangedLinesCoverage.Evaluate(coverage, changed, projects, solution, []);

        Assert.Empty(result.NotMeasuredPaths);
        Assert.Equal(0, result.Total);
        Assert.Empty(result.UncoveredLinesByFile);
        Assert.Empty(result.ToFindings(80));
    }

    [Fact]
    public void ChangedFileWithNoOwningProject_AndNoCoverage_IsNotMeasured()
    {
        ChangedLinesCoverageResult result = Evaluate(
            Coverage(("src/Lib/A.cs", [(1, 1)])), Changed(("scripts/Tool.cs", Whole())));

        Assert.Equal(["scripts/Tool.cs"], result.NotMeasuredPaths, StringComparer.Ordinal);
        Assert.Equal(0, result.Total);
    }

    [Fact]
    public void ChangedFileWithNoOwningProject_ButWithCoverage_IsCounted()
    {
        ChangedLinesCoverageResult result = Evaluate(
            Coverage(("scripts/Tool.cs", [(1, 1), (2, 0)])), Changed(("scripts/Tool.cs", Whole())));

        Assert.Empty(result.NotMeasuredPaths);
        Assert.Equal(2, result.Total);
        Assert.Equal(1, result.Covered);
        Assert.Equal([2], result.UncoveredLinesByFile["scripts/Tool.cs"]);
    }

    [Fact]
    public void ChangedFileInAnInSolutionProductionProject_IsCounted_NotConfusedWithAParentDirectory()
    {
        string[] projects = ["src", "src/Lib"];
        ChangedLinesCoverageResult result = ChangedLinesCoverage.Evaluate(
            Coverage(("src/Lib/A.cs", [(1, 0)])),
            Changed(("src/Lib/A.cs", Whole())),
            projects,
            ["src/Lib"],
            []);

        Assert.Equal(1, result.Total);
        Assert.Equal(0, result.Covered);
        Assert.Equal([1], result.UncoveredLinesByFile["src/Lib/A.cs"]);
        Assert.Empty(result.NotMeasuredPaths);
    }

    [Fact]
    public void NoExecutableChangedLines_GiveNullPercentageAndNoFloorFindings()
    {
        FileCoverage coverage = Coverage(("src/Lib/A.cs", [(1, 0), (50, 0)]));

        ChangedLinesCoverageResult result = Evaluate(coverage, Changed(("src/Lib/A.cs", Ranges((10, 20)))));

        Assert.Equal(0, result.Total);
        Assert.Null(result.Percentage);
        Assert.Empty(result.ToFindings(80));
    }

    [Fact]
    public void BelowTheFloor_GivesOneNotePerFileInOrdinalOrderAtItsFirstUncoveredLine()
    {
        FileCoverage coverage = Coverage(
            ("src/Lib/b.cs", [(30, 0)]),
            ("src/Lib/A.cs", [(12, 0), (13, 0), (14, 0), (20, 0), (21, 1)]),
            ("src/Lib/C.cs", [(1, 1)]));
        ChangedLines changed = Changed(
            ("src/Lib/b.cs", Whole()),
            ("src/Lib/A.cs", Whole()),
            ("src/Lib/C.cs", Whole()));

        List<Finding> findings = Evaluate(coverage, changed).ToFindings(80);

        Assert.Equal(2, findings.Count);
        Finding first = findings[0];
        Assert.Equal("SYT-COVERAGE", first.RuleId);
        Assert.Equal("error", first.Level);
        Assert.Equal("error", findings[1].Level);
        Assert.Equal("src/Lib/A.cs", first.Path);
        Assert.Equal(12, first.StartLine);
        Assert.Equal(12, first.EndLine);
        Assert.Equal(
            "changed-lines coverage is 28.6% (2/7), below the floor of 80%; uncovered changed lines here: 12-14, 20",
            first.Message);
        Finding second = findings[1];
        Assert.Equal("SYT-COVERAGE", second.RuleId);
        Assert.Equal("src/Lib/b.cs", second.Path);
        Assert.Equal(30, second.StartLine);
        Assert.Equal(
            "changed-lines coverage is 28.6% (2/7), below the floor of 80%; uncovered changed lines here: 30",
            second.Message);
    }

    [Fact]
    public void AtOrAboveTheFloor_GivesNoFloorFindings()
    {
        FileCoverage coverage = Coverage(("src/Lib/A.cs", Uniform(10, 8)));
        ChangedLinesCoverageResult result = Evaluate(coverage, Changed(("src/Lib/A.cs", Whole())));

        Assert.Equal(80.0, result.Percentage);
        Assert.Empty(result.ToFindings(80));
        Assert.Empty(Evaluate(Coverage(("src/Lib/A.cs", Uniform(10, 10))), Changed(("src/Lib/A.cs", Whole()))).ToFindings(80));
    }

    [Fact]
    public void RoundingToThePrintedValue_DecidesTheFloor()
    {
        // 3998/5000 = 79.96%: printed as 80.0%, so it meets the floor of 80.
        ChangedLinesCoverageResult meets = Evaluate(
            Coverage(("src/Lib/A.cs", Uniform(5000, 3998))), Changed(("src/Lib/A.cs", Whole())));
        // 3997/5000 = 79.94%: printed as 79.9%, below the floor.
        ChangedLinesCoverageResult below = Evaluate(
            Coverage(("src/Lib/A.cs", Uniform(5000, 3997))), Changed(("src/Lib/A.cs", Whole())));

        Assert.Empty(meets.ToFindings(80));
        Finding finding = Assert.Single(below.ToFindings(80));
        Assert.StartsWith("changed-lines coverage is 79.9% (3997/5000), below the floor of 80%;", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NotMeasuredNote_IsAtLineOneWithTheExactMessage_WhetherOrNotTheFloorIsMet()
    {
        FileCoverage coverage = Coverage(("src/Lib/A.cs", [(1, 1)]));
        ChangedLines changed = Changed(("src/Lib/A.cs", Whole()), ("src/Other/N.cs", Whole()));

        Finding finding = Assert.Single(Evaluate(coverage, changed).ToFindings(80));

        Assert.Equal("SYT-COVERAGE", finding.RuleId);
        Assert.Equal("note", finding.Level);
        Assert.Equal("src/Other/N.cs", finding.Path);
        Assert.Equal(1, finding.StartLine);
        Assert.Equal(1, finding.EndLine);
        Assert.Equal(
            "src/Other/N.cs changed, but no test run measured it: no selected test project loads its assembly",
            finding.Message);
    }

    [Fact]
    public void NotMeasuredNote_FollowsTheFloorFindings_WhenTheFloorIsMissed()
    {
        FileCoverage coverage = Coverage(("src/Lib/A.cs", [(1, 0)]));
        ChangedLines changed = Changed(("src/Lib/A.cs", Whole()), ("src/Other/N.cs", Whole()));

        List<Finding> findings = Evaluate(coverage, changed).ToFindings(80);

        Assert.Equal(2, findings.Count);
        Assert.Equal("src/Lib/A.cs", findings[0].Path);
        Assert.Equal("src/Other/N.cs", findings[1].Path);
    }

    [Fact]
    public void Message_UsesTheInvariantCulture()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        CultureInfo german = CultureInfo.GetCultureInfo("de-DE");
        Assert.Equal(",", german.NumberFormat.NumberDecimalSeparator);
        FileCoverage coverage = Coverage(("src/Lib/A.cs", Uniform(8, 1)));
        ChangedLinesCoverageResult result = Evaluate(coverage, Changed(("src/Lib/A.cs", Whole())));

        List<Finding> findings;
        CultureInfo.CurrentCulture = german;
        try
        {
            findings = result.ToFindings(80);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }

        Finding finding = Assert.Single(findings);
        Assert.StartsWith("changed-lines coverage is 12.5% (1/8), below the floor of 80%;", finding.Message, StringComparison.Ordinal);
    }
}
