namespace Sy11a.Test.Tests;

public sealed class SlowestTestsTests
{
    private static TimedTest Row(string name, string project, double? seconds)
        => new(name, project, "small", seconds is double s ? TimeSpan.FromSeconds(s) : null);

    [Fact]
    public void Select_OrdersByDurationDescending_ThenNameThenProjectOrdinal_AndTakesCount()
    {
        TimedTest[] rows =
        [
            Row("b", "p2", 1),
            Row("b", "p1", 1),
            Row("a", "p9", 1),
            Row("z", "p1", 5),
            Row("B", "p1", 1),
            Row("c", "p1", 0.5),
        ];

        IReadOnlyList<TimedTest> result = SlowestTests.Select(rows, 5);

        Assert.Equal(
            ["z|p1", "B|p1", "a|p9", "b|p1", "b|p2"],
            result.Select(t => $"{t.TestName}|{t.ProjectPath}"),
            StringComparer.Ordinal);
    }

    [Fact]
    public void Select_DropsRowsWithoutADuration()
    {
        IReadOnlyList<TimedTest> result = SlowestTests.Select([Row("a", "p", seconds: null), Row("b", "p", 1)], 10);

        Assert.Equal("b", Assert.Single(result).TestName);
    }

    [Fact]
    public void Select_ReturnsAllRows_WhenThereAreFewerThanCount()
        => Assert.Equal(2, SlowestTests.Select([Row("a", "p", 1), Row("b", "p", 2)], 10).Count);

    [Fact]
    public void Select_ReturnsNothing_ForACountOfZero()
        => Assert.Empty(SlowestTests.Select([Row("a", "p", 1)], 0));
}
