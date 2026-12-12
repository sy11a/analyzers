using Sy11a.Docs.Rules;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The Codex <c>AGENTS.md</c> chain (case 0009 R-042, clarification 2026-10-26, slice 8): the chain of a level is the bytes of the levels at
/// or above it, the root first; only the level the cut falls in is reported, the deeper ones are not.
/// </summary>
public sealed class CodexChainTests
{
    private const int CutOff = 32768;

    // The root of the repository, the directory of the root AGENTS.md.
    private static readonly string _root = string.Empty;

    private static Dictionary<string, int> Levels(params (string Directory, int Bytes)[] levels)
        => levels.ToDictionary(level => level.Directory, level => level.Bytes, StringComparer.Ordinal);

    [Fact]
    public void FirstOver_IsEmptyAtTheCutOff()
        => Assert.Empty(CodexChain.FirstOver(Levels((_root, 16000), ("sub", 16768)), CutOff));

    [Fact]
    public void FirstOver_ReportsTheLevelTheCutFallsInAndNoDeeperOne()
        => Assert.Equal([("sub", 32769L)], CodexChain.FirstOver(Levels((_root, 16000), ("sub", 16769), ("sub/deep", 10), ("sub/deep/er", 10)), CutOff));

    [Fact]
    public void FirstOver_ReportsTheRootAloneWhenTheRootIsPastTheCutOff()
        => Assert.Equal([(_root, 32769L)], CodexChain.FirstOver(Levels((_root, 32769), ("a", 1), ("b", 1)), CutOff));

    [Fact]
    public void FirstOver_ReportsEachBranchOnItsOwnInOrdinalOrder()
    {
        Assert.Equal(
            [("B", 32769L), ("a", 32800L)],
            CodexChain.FirstOver(Levels((_root, 16000), ("a", 16800), ("B", 16769), ("c", 16768)), CutOff));
    }

    [Fact]
    public void FirstOver_CountsALevelOfZeroBytesAsNoBytes()
        => Assert.Equal([("a/b", 32769L)], CodexChain.FirstOver(Levels((_root, 32768), ("a", 0), ("a/b", 1)), CutOff));

    [Fact]
    public void FirstOver_SkipsADirectoryThatIsNoLevel()
        => Assert.Equal([("a/b/c", 32769L)], CodexChain.FirstOver(Levels((_root, 16000), ("a/b/c", 16769)), CutOff));

    // The sizes are summed in a long: an int sum of the two levels would wrap to a negative number and report nothing.
    [Fact]
    public void FirstOver_SumsTheChainWithoutWrapping()
        => Assert.Equal([("a", 2147483648L)], CodexChain.FirstOver(Levels((_root, 1), ("a", int.MaxValue)), CutOff));

    [Fact]
    public void FirstOver_IsEmptyForNoLevel()
        => Assert.Empty(CodexChain.FirstOver(Levels(), CutOff));

    [Fact]
    public void FirstOver_ThrowsForNoMap()
        => Assert.Throws<ArgumentNullException>(() => CodexChain.FirstOver(null!, CutOff));

    [Fact]
    public void Chain_IsTheLevelsFromTheRootToTheDirectory()
        => Assert.Equal([_root, "a", "a/b/c"], CodexChain.Chain(Levels((_root, 1), ("a", 2), ("a/b/c", 3), ("a/x", 4), ("b", 5)), "a/b/c"));

    [Fact]
    public void Chain_OfADirectoryThatIsNoLevelHoldsTheLevelsAboveIt()
        => Assert.Equal(["a"], CodexChain.Chain(Levels(("a", 2), ("a/b/c", 3)), "a/b"));

    [Fact]
    public void Chain_OfTheRootIsTheRoot()
        => Assert.Equal([_root], CodexChain.Chain(Levels((_root, 1), ("a", 2)), _root));
}
