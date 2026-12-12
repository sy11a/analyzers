using Sy11a.Gate.Affected;

namespace Sy11a.Gate.Tests;

public sealed class ChangedLinesTests
{
    private static ChangedLines Of(string path, ChangedFileLines lines)
        => new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal) { [path] = lines }, NoRepositoryRoot.Value);

    private static ChangedLines Range(int start, int end)
        => Of("a.cs", new ChangedFileLines(WholeFile: false, [new ChangedLineRange(start, end)]));

    [Theory]
    [InlineData(1, 20, true)]
    [InlineData(20, 30, true)]
    [InlineData(25, 40, true)]
    [InlineData(30, 40, true)]
    [InlineData(10, 20, true)]
    [InlineData(22, 25, true)]
    [InlineData(1, 10, false)]
    [InlineData(1, 19, false)]
    [InlineData(31, 40, false)]
    public void Touches_ChecksOverlapAtEachEdge(int start, int end, bool expected)
    {
        ChangedLines lines = Range(20, 30);

        Assert.Equal(expected, lines.Touches("a.cs", start, end));
    }

    [Fact]
    public void Touches_WholeFile_IsTrueForAnyLines()
    {
        ChangedLines lines = Of("a.cs", new ChangedFileLines(WholeFile: true, []));

        Assert.True(lines.Touches("a.cs", 500, 600));
    }

    [Fact]
    public void Touches_UnlistedPath_IsFalse() => Assert.False(Range(1, 100).Touches("b.cs", 1, 5));

    [Fact]
    public void IsChanged_FileWithNoRanges_IsTrueAndTouchesNothing()
    {
        ChangedLines lines = Of("gone.cs", new ChangedFileLines(WholeFile: false, []));

        Assert.True(lines.IsChanged("gone.cs"));
        Assert.False(lines.Touches("gone.cs", 1, 1000));
        Assert.False(lines.IsChanged("other.cs"));
    }

    [Theory]
    [InlineData("App/a/b.cs")]
    [InlineData("App\\a\\b.cs")]
    [InlineData("App/a\\b.cs")]
    public void BackslashAndSlashPaths_FindTheSameEntryOnEveryOs(string key)
    {
        ChangedLines lines = Of(key, new ChangedFileLines(WholeFile: false, [new ChangedLineRange(5, 5)]));

        foreach (string lookup in new[] { "App/a/b.cs", "App\\a\\b.cs", "App/a\\b.cs" })
        {
            Assert.True(lines.IsChanged(lookup));
            Assert.True(lines.Touches(lookup, 5, 5));
            Assert.False(lines.Touches(lookup, 6, 9));
            Assert.True(lines.TouchesOrDeletesWithin(lookup, 5, 5));
            Assert.False(lines.IsWholeFile(lookup));
        }

        Assert.Equal(["App/a/b.cs"], lines.Files.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void IsWholeFile_IsTrueOnlyForAWholeFileEntry_AndNormalisesTheLookup()
    {
        ChangedLines lines = new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal)
        {
            ["new/n.cs"] = new(WholeFile: true, []),
            ["edit/e.cs"] = new(WholeFile: false, [new ChangedLineRange(1, 1)]),
        }, NoRepositoryRoot.Value);

        Assert.Equal(
            (true, true, false, false),
            (lines.IsWholeFile("new/n.cs"), lines.IsWholeFile("new\\n.cs"), lines.IsWholeFile("edit/e.cs"), lines.IsWholeFile("missing.cs")));
    }

    [Fact]
    public void CollidingBackslashAndSlashKeys_MergeIntoOneWholeFileEntry()
    {
        ChangedLines lines = new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal)
        {
            ["a\\b.cs"] = new(WholeFile: false, [new ChangedLineRange(5, 5)]),
            ["a/b.cs"] = new(WholeFile: false, [new ChangedLineRange(9, 9)]),
        }, NoRepositoryRoot.Value);

        KeyValuePair<string, ChangedFileLines> entry = Assert.Single(lines.Files);
        Assert.Equal("a/b.cs", entry.Key);
        Assert.True(entry.Value.WholeFile);
        Assert.True(lines.IsWholeFile("a\\b.cs"));
        Assert.True(lines.Touches("a/b.cs", 100, 100));
        Assert.True(lines.Touches("a\\b.cs", 1, 1));
    }

    // #1246 follow-up: a changed gitlink covers its own path and every path under it, on a segment boundary.
    [Theory]
    [InlineData("sub", true)]
    [InlineData("sub/eng/tier.props", true)]
    [InlineData("sub\\eng\\tier.props", true)]
    [InlineData("subx/tier.props", false)]
    [InlineData("su", false)]
    [InlineData("other/sub/tier.props", false)]
    public void IsUnderChangedGitlink_CoversTheGitlinkAndThePathsUnderIt(string path, bool expected)
    {
        ChangedLines lines = Of("sub", new ChangedFileLines(WholeFile: false, [new ChangedLineRange(1, 1)]) { IsGitlink = true });

        Assert.Equal(expected, lines.IsUnderChangedGitlink(path));
    }

    // A changed entry that is no gitlink (a file named like a directory prefix) covers nothing under it.
    [Fact]
    public void IsUnderChangedGitlink_IsFalseUnderAnEntryThatIsNoGitlink()
    {
        ChangedLines lines = Of("sub", new ChangedFileLines(WholeFile: true, []));

        Assert.False(lines.IsUnderChangedGitlink("sub/eng/tier.props"));
        Assert.False(lines.IsUnderChangedGitlink("sub"));
    }

    [Fact]
    public void IsUnderChangedGitlink_NullPath_Throws()
        => Assert.Throws<ArgumentNullException>(() => Range(1, 1).IsUnderChangedGitlink(null!));

    // 0f661290: two spellings that collapse to one key merge fail closed into a whole file, and a gitlink flag on
    // either side survives the merge, in either insertion order.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void CollidingKeys_KeepTheGitlinkFlagOfEitherSide(bool rawIsGitlink, bool slashIsGitlink)
    {
        ChangedLines lines = new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal)
        {
            ["a\\sub"] = new(WholeFile: false, [new ChangedLineRange(1, 1)]) { IsGitlink = rawIsGitlink },
            ["a/sub"] = new(WholeFile: false, [new ChangedLineRange(1, 1)]) { IsGitlink = slashIsGitlink },
        }, NoRepositoryRoot.Value);

        KeyValuePair<string, ChangedFileLines> entry = Assert.Single(lines.Files);
        Assert.True(entry.Value.WholeFile);
        Assert.True(entry.Value.IsGitlink);
        Assert.True(lines.IsUnderChangedGitlink("a/sub/eng/tier.props"));
    }

    [Fact]
    public void CollidingKeys_NeitherAGitlink_StayNoGitlink()
    {
        ChangedLines lines = new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal)
        {
            ["a\\sub"] = new(WholeFile: false, []),
            ["a/sub"] = new(WholeFile: false, []),
        }, NoRepositoryRoot.Value);

        Assert.False(Assert.Single(lines.Files).Value.IsGitlink);
        Assert.False(lines.IsUnderChangedGitlink("a/sub/x.props"));
    }

    // Opus batch 92985711 minor 4: the case rule is the repository's own (git's core.ignorecase), not the running OS's.
    // Under a root no git answers for, the rule is Ordinal on every OS: two case spellings are two files and two
    // entries. (The folding rule of a repository with core.ignorecase=true: Sy11a.Gate.ProcessTests.GitPathCaseTests.)
    [Fact]
    public void CaseVariantKeys_StayTwoEntries_UnderARootNoGitAnswersFor()
    {
        ChangedLines lines = new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal)
        {
            ["Eng/Tier.props"] = new(WholeFile: false, [new ChangedLineRange(2, 2)]),
            ["eng/tier.props"] = new(WholeFile: false, [new ChangedLineRange(9, 9)]) { IsGitlink = true },
        }, NoRepositoryRoot.Value);

        Assert.Equal(2, lines.Files.Count);
        Assert.False(lines.IsWholeFile("Eng/Tier.props"));
        Assert.True(lines.Touches("Eng/Tier.props", 2, 2));
        Assert.False(lines.Touches("Eng/Tier.props", 9, 9));
        Assert.False(lines.IsChanged("ENG/TIER.PROPS"));
        Assert.False(lines.IsUnderChangedGitlink("Eng/Tier.props/x"));
        Assert.True(lines.IsUnderChangedGitlink("eng/tier.props/x"));
    }

    // Opus batch 92985711 minor 4: the comparer and the comparison of a root are one rule; a root no git answers for
    // is the case-sensitive Ordinal rule on every OS, the answer that never folds two distinct paths.
    [Fact]
    public void PathCaseRule_OfARootNoGitAnswersFor_IsOrdinal()
    {
        StringComparer comparer = PathHelper.PathCaseComparerFor(NoRepositoryRoot.Value);

        Assert.Equal(StringComparison.Ordinal, PathHelper.PathCaseComparisonFor(NoRepositoryRoot.Value));
        Assert.False(comparer.Equals("Eng/Tier.props", "eng/tier.props"));
        Assert.True(comparer.Equals("eng/tier.props", "eng/tier.props"));
        Assert.False(comparer.Equals("eng/tier.props", "eng/tier.prop"));
    }

    private static ChangedLines WholeKeys(params string[] keys)
        => NoRepositoryRoot.WholeFiles(keys);

    [Fact]
    public void GetDiskPath_SingleSlashKey_ReturnsItself()
    {
        ChangedLines lines = WholeKeys("App/a/b.cs");

        Assert.Equal("App/a/b.cs", lines.GetDiskPath("App/a/b.cs"));
        Assert.Equal("App/a/b.cs", lines.GetDiskPath("App\\a\\b.cs"));
    }

    [Theory]
    [InlineData("App/a/b.cs")]
    [InlineData("App\\a\\b.cs")]
    public void GetDiskPath_SingleRawBackslashKey_ReturnsTheRawKey(string asked)
    {
        ChangedLines lines = WholeKeys("App\\a\\b.cs");

        Assert.Equal("App\\a\\b.cs", lines.GetDiskPath(asked));
    }

    [Theory]
    [InlineData(true, "a/b.cs")]
    [InlineData(true, "a\\b.cs")]
    [InlineData(false, "a/b.cs")]
    [InlineData(false, "a\\b.cs")]
    public void GetDiskPath_CollapsedPair_ReturnsTheSlashKeyInEitherInsertionOrder(bool rawFirst, string asked)
    {
        ChangedLines lines = rawFirst ? WholeKeys("a\\b.cs", "a/b.cs") : WholeKeys("a/b.cs", "a\\b.cs");

        Assert.Equal("a/b.cs", lines.GetDiskPath(asked));
    }

    [Fact]
    public void GetDiskPath_UnknownPath_IsReturnedUnchanged()
    {
        ChangedLines lines = WholeKeys("a/b.cs");

        Assert.Equal("other\\x.cs", lines.GetDiskPath("other\\x.cs"));
        Assert.Equal("other/x.cs", lines.GetDiskPath("other/x.cs"));
    }
}
