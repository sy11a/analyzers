using Sy11a.Docs.Repository;
using Sy11a.Docs.Rules;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// What counts as an entry file of a level (case 0009 R-022): an index entry that is a regular file or a symlink; a gitlink, a tree
/// and any other mode are not, and neither is no entry at all.
/// </summary>
public sealed class EntryFilesTests
{
    [Theory]
    [InlineData("100644", true)]
    [InlineData("100755", true)]
    [InlineData("120000", true)]
    [InlineData("160000", false)]
    [InlineData("040000", false)]
    [InlineData("", false)]
    [InlineData("0100644", false)]
    public void IsEntryFile_IsTrueOnlyForARegularFileOrASymlink(string mode, bool expected)
    {
        IndexEntry entry = new("AGENTS.md", mode, "e69de29bb2d1d6434b8b29ae775ad8c2e48c5391");

        Assert.Equal(expected, EntryFiles.IsEntryFile(entry));
    }

    [Fact]
    public void IsEntryFile_IsFalseForNoEntry()
        => Assert.False(EntryFiles.IsEntryFile(null));
}
