using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #486-3: the one ordinal first-wins dedup the sandbox bind lists share.
/// </summary>
public sealed class FirstWinsPathsTests
{
    [Fact]
    public void AddAll_KeepsTheFirstOccurrenceInOrderAndAcrossCalls()
    {
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        List<string> into = [];

        FirstWinsPaths.AddAll(["/a", "/b", "/a"], seen, into);
        FirstWinsPaths.AddAll(["/c", "/b"], seen, into);

        Assert.Equal(["/a", "/b", "/c"], into);
    }

    [Fact]
    public void Add_IsOrdinalAndReportsWhetherThePathWasAdded()
    {
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        List<string> into = [];

        Assert.True(FirstWinsPaths.Add("/a/B", seen, into));
        Assert.True(FirstWinsPaths.Add("/a/b", seen, into));
        Assert.False(FirstWinsPaths.Add("/a/B", seen, into));
        Assert.Equal(["/a/B", "/a/b"], into);
    }
}
