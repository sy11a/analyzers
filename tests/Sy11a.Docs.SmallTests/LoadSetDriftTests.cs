using Sy11a.Docs.Rules;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The comparison of the two start sets (case 0009 R-083, clarification 2026-10-26, slice 8): every file only one set holds, with its
/// bytes and its side; the Claude Code files first, each side in ordinal order of the path.
/// </summary>
public sealed class LoadSetDriftTests
{
    private static Dictionary<string, int> Set(params (string Path, int Bytes)[] files)
        => files.ToDictionary(file => file.Path, file => file.Bytes, StringComparer.Ordinal);

    [Fact]
    public void Compare_ListsTheFilesOfEachSideThatTheOtherDoesNotHold()
    {
        IReadOnlyList<DriftEntry> drift = LoadSetDrift.Compare(
            Set(("AGENTS.md", 9), ("docs/k.md", 100), (".claude/rules/r.md", 20)),
            Set(("AGENTS.md", 9), ("notes/a.md", 60)));

        Assert.Equal(
            [new DriftEntry(".claude/rules/r.md", 20, DriftSide.ClaudeOnly), new DriftEntry("docs/k.md", 100, DriftSide.ClaudeOnly), new DriftEntry("notes/a.md", 60, DriftSide.OpencodeOnly)],
            drift);
    }

    // The side orders first: an opencode file whose path sorts first still comes after every Claude Code file; within a side the order
    // is ordinal ('B' before 'a').
    [Fact]
    public void Compare_OrdersBySideAndThenOrdinallyByPath()
    {
        IReadOnlyList<DriftEntry> drift = LoadSetDrift.Compare(Set(("z.md", 1), ("y.md", 2)), Set(("a.md", 3), ("B.md", 4)));

        Assert.Equal(
            [new DriftEntry("y.md", 2, DriftSide.ClaudeOnly), new DriftEntry("z.md", 1, DriftSide.ClaudeOnly), new DriftEntry("B.md", 4, DriftSide.OpencodeOnly), new DriftEntry("a.md", 3, DriftSide.OpencodeOnly)],
            drift);
    }

    // A file both sets hold is no drift, whatever size each side gives it.
    [Fact]
    public void Compare_LeavesOutAFileBothSetsHold()
        => Assert.Empty(LoadSetDrift.Compare(Set(("AGENTS.md", 9), ("docs/x.md", 100)), Set(("docs/x.md", 50), ("AGENTS.md", 9))));

    // The comparison is by the exact path: a case variant is another file.
    [Fact]
    public void Compare_ComparesPathsOrdinally()
    {
        Assert.Equal(
            [new DriftEntry("agents.md", 9, DriftSide.ClaudeOnly), new DriftEntry("AGENTS.md", 9, DriftSide.OpencodeOnly)],
            LoadSetDrift.Compare(Set(("agents.md", 9)), Set(("AGENTS.md", 9))));
    }

    [Fact]
    public void Compare_OfOneEmptySideIsTheWholeOtherSide()
        => Assert.Equal([new DriftEntry("notes/a.md", 60, DriftSide.OpencodeOnly)], LoadSetDrift.Compare(Set(), Set(("notes/a.md", 60))));

    [Fact]
    public void Compare_OfTwoEmptySetsIsEmpty()
        => Assert.Empty(LoadSetDrift.Compare(Set(), Set()));

    [Fact]
    public void Compare_ThrowsForNoSet()
    {
        _ = Assert.Throws<ArgumentNullException>(() => LoadSetDrift.Compare(null!, Set()));
        _ = Assert.Throws<ArgumentNullException>(() => LoadSetDrift.Compare(Set(), null!));
    }
}
