using Sy11a.Gate.Variants;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.SmallTests;

// Case 0006 R-044 (step 4 S4): which failing findings the per-file habit covers. A finding of a family the file has a
// habit for is dropped only where its start lies inside one of the family's counted head sites (DroppableSites; SARIF
// spans, 1-based, end column exclusive); a changed line alone, or an overlap that starts before the site, drops
// nothing. An IDE1006 (field-prefix) finding is dropped only on an exact droppable span (track C ruling).
public sealed class ProfileHabitsTests
{
    private const string Path = "App/x.cs";

    private static readonly FileHabitFamily _varVsExplicit = new(
        "var-vs-explicit",
        ["IDE0007", "IDE0008"],
        "IDE0007",
        "var",
        0.9,
        [new HabitSpan(10, 9, 10, 15)],
        [new FileHabitDeviation("explicit", new HabitSpan(10, 9, 10, 15))]);

    private static readonly FileHabitFamily _fieldPrefix = new(
        "field-prefix",
        ["IDE1006"],
        "IDE1006",
        "underscore",
        1.0,
        [new HabitSpan(4, 17, 4, 23)],
        []);

    private static readonly ProfileHabits _habits = new(
        [],
        new Dictionary<string, IReadOnlyList<FileHabitFamily>>(StringComparer.Ordinal)
        {
            [Path] = [_varVsExplicit, _fieldPrefix],
        });

    // The finding's start anchors the drop: it must lie in [site start, site end), lexicographic on (line, column); the
    // finding's end does not matter.
    [Theory]
    [InlineData("IDE0007", 10, 9, 10, 15)]
    [InlineData("IDE0008", 10, 9, 10, 15)]
    [InlineData("IDE0008", 10, 10, 10, 12)]
    [InlineData("IDE0008", 10, 14, 10, 20)]
    [InlineData("IDE0008", 10, 12, 12, 3)]
    [InlineData("IDE0008", 10, 9, 40, 1)]
    [InlineData("IDE0008", 10, 12, 10, 12)]
    [InlineData("IDE0008", 10, 14, 10, 14)]
    public void AFindingStartingInsideACountedSite_IsDropped(string ruleId, int startLine, int startColumn, int endLine, int endColumn)
        => Assert.True(_habits.Drops(ruleId, Path, startLine, startColumn, endLine, endColumn));

    [Fact]
    public void AZeroWidthFindingAtTheSitesStart_IsDropped()
        => Assert.True(_habits.Drops("IDE0008", Path, 10, 9, 10, 9));

    // A finding that starts before the site stays, however much of the site it overlaps or contains: an outer
    // whole-statement finding is not the habit's to drop.
    [Theory]
    [InlineData(10, 1, 10, 40)]
    [InlineData(9, 1, 11, 1)]
    [InlineData(10, 5, 10, 10)]
    [InlineData(8, 1, 10, 10)]
    [InlineData(10, 8, 10, 15)]
    public void AFindingStartingBeforeTheSite_IsKept_EvenWhenItOverlapsOrContainsIt(int startLine, int startColumn, int endLine, int endColumn)
        => Assert.False(_habits.Drops("IDE0008", Path, startLine, startColumn, endLine, endColumn));

    // Half-open spans: a finding that ends where the site starts, or starts where the site ends, is outside it.
    [Theory]
    [InlineData(10, 1, 10, 9)]
    [InlineData(10, 15, 10, 20)]
    [InlineData(8, 1, 10, 9)]
    [InlineData(10, 15, 12, 1)]
    [InlineData(9, 9, 9, 15)]
    [InlineData(11, 9, 11, 15)]
    public void AFindingTouchingTheSiteOnlyAtABoundary_OrOnAnotherLine_IsKept(int startLine, int startColumn, int endLine, int endColumn)
        => Assert.False(_habits.Drops("IDE0008", Path, startLine, startColumn, endLine, endColumn));

    [Theory]
    [InlineData(10, 15)]
    [InlineData(10, 3)]
    [InlineData(10, 20)]
    [InlineData(11, 9)]
    public void AZeroWidthFindingOutsideTheSite_IsKept(int line, int column)
        => Assert.False(_habits.Drops("IDE0008", Path, line, column, line, column));

    // The re-review MAJOR: in a file whose braces habit is omitted, only the nested `foreach (var x in xs) M(x);` line
    // (8) changed, so its `foreach` keyword (8:13-8:20) is the only counted site. The outer if-else (5:9-14:10, RCS1004)
    // and its block (6:9-10:10, RCS1002) contain that site but start before it, so they stay; IDE0011 on the `foreach`
    // keyword itself drops.
    [Fact]
    public void AnOuterStatementFinding_IsNotDroppedByANestedCountedSite()
    {
        FileHabitFamily braces = new(
            "braces",
            ["IDE0011", "RCS1002", "RCS1002FadeOut", "RCS1004", "RCS1004FadeOut"],
            "IDE0011",
            "omitted",
            0.9,
            [new HabitSpan(8, 13, 8, 20)],
            []);
        ProfileHabits habits = new(
            [],
            new Dictionary<string, IReadOnlyList<FileHabitFamily>>(StringComparer.Ordinal) { [Path] = [braces] });

        Assert.False(habits.Drops("RCS1004", Path, 5, 9, 14, 10));
        Assert.False(habits.Drops("RCS1002", Path, 6, 9, 10, 10));
        Assert.True(habits.Drops("IDE0011", Path, 8, 13, 8, 20));
    }

    // The review MAJOR: a site the counter does not count (`var x = Compute();`) gives the family no droppable site, so
    // the analyzer finding on that changed line stays, even though the file has the habit.
    [Fact]
    public void AFamilyWithoutDroppableSites_DropsNothing_EvenWhereItsRuleReports()
    {
        FileHabitFamily uncounted = _varVsExplicit with { DroppableSites = [], Deviations = [] };
        ProfileHabits habits = new(
            [],
            new Dictionary<string, IReadOnlyList<FileHabitFamily>>(StringComparer.Ordinal) { [Path] = [uncounted] });

        Assert.False(habits.Drops("IDE0008", Path, 10, 9, 10, 15));
        Assert.False(habits.Drops("IDE0008", Path, 10, 9, 10, 9));
    }

    [Fact]
    public void AnyOfSeveralSitesOfAFamily_DropsAFindingOverIt()
    {
        FileHabitFamily twoSites = _varVsExplicit with { DroppableSites = [new HabitSpan(3, 9, 3, 15), new HabitSpan(7, 9, 7, 12)] };
        ProfileHabits habits = new(
            [],
            new Dictionary<string, IReadOnlyList<FileHabitFamily>>(StringComparer.Ordinal) { [Path] = [twoSites] });

        Assert.True(habits.Drops("IDE0008", Path, 3, 9, 3, 15));
        Assert.True(habits.Drops("IDE0008", Path, 7, 9, 7, 12));
        Assert.False(habits.Drops("IDE0008", Path, 5, 9, 5, 12));
    }

    [Fact]
    public void AnIde1006FindingOnTheExactDroppableSpan_IsDropped()
        => Assert.True(_habits.Drops("IDE1006", Path, 4, 17, 4, 23));

    // Overlapping is not enough for the field-prefix family: only the exact span drops.
    [Theory]
    [InlineData(4, 16, 4, 23)]
    [InlineData(4, 17, 4, 22)]
    [InlineData(4, 18, 4, 20)]
    [InlineData(4, 17, 4, 17)]
    [InlineData(4, 17, 5, 23)]
    [InlineData(3, 17, 4, 23)]
    [InlineData(4, 1, 4, 80)]
    public void AnIde1006FindingOnAnyOtherSpan_IsKept_EvenWhereItOverlapsTheSite(int startLine, int startColumn, int endLine, int endColumn)
        => Assert.False(_habits.Drops("IDE1006", Path, startLine, startColumn, endLine, endColumn));

    [Theory]
    [InlineData("CA2100")]
    [InlineData("ide0008")]
    [InlineData("IDE0009")]
    public void ARuleNoFamilyOfTheFileNames_IsKept(string ruleId)
        => Assert.False(_habits.Drops(ruleId, Path, 10, 9, 10, 15));

    [Theory]
    [InlineData("App/y.cs")]
    [InlineData("app/x.cs")]
    [InlineData("App\\x.cs")]
    public void AFileWithoutAHabit_DropsNothing(string path)
        => Assert.False(_habits.Drops("IDE0008", path, 10, 9, 10, 15));

    [Fact]
    public void NullArguments_Throw()
    {
        _ = Assert.Throws<ArgumentNullException>(() => _habits.Drops(null!, Path, 1, 1, 1, 1));
        _ = Assert.Throws<ArgumentNullException>(() => _habits.Drops("IDE0008", null!, 1, 1, 1, 1));
    }

    [Fact]
    public void TheWarningComparer_OrdersByPathThenLineThenColumn()
    {
        ProfileFinding[] findings =
        [
            Warning("b.cs", 1, 1),
            Warning("a.cs", 2, 5),
            Warning("a.cs", 2, 1),
            Warning("a.cs", 1, 9),
            Warning("B.cs", 9, 9),
        ];

        Array.Sort(findings, ProfileHabitStep.WarningComparer.Instance);

        Assert.Equal<(string, int, int)>(
            [("B.cs", 9, 9), ("a.cs", 1, 9), ("a.cs", 2, 1), ("a.cs", 2, 5), ("b.cs", 1, 1)],
            findings.Select(static f => (f.Path, f.StartLine, f.StartColumn)));
    }

    [Fact]
    public void TheWarningComparer_PutsNullFirst_AndSameReferenceIsEqual()
    {
        ProfileFinding finding = Warning("a.cs", 1, 1);
        ProfileHabitStep.WarningComparer comparer = ProfileHabitStep.WarningComparer.Instance;

        Assert.Equal(0, comparer.Compare(finding, finding));
        Assert.Equal(0, comparer.Compare(x: null, y: null));
        Assert.True(comparer.Compare(x: null, finding) < 0);
        Assert.True(comparer.Compare(finding, y: null) > 0);
        Assert.Equal(0, comparer.Compare(finding, Warning("a.cs", 1, 1)));
    }

    private static ProfileFinding Warning(string path, int line, int column)
        => new("IDE0007", "warning", "m", path, line, column, line, column + 3, Kind: "consistency", Effect: "warn");
}
