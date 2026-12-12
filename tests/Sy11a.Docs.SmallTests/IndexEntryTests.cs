using Sy11a.Docs.Repository;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The mode helpers of an index entry (case 0009 R-005): the mode is the one of the git index, never the one of the disk.
/// </summary>
public sealed class IndexEntryTests
{
    [Theory]
    [InlineData("120000", true, false, false, false)]
    [InlineData("100644", false, false, true, false)]
    [InlineData("100755", false, true, true, false)]
    [InlineData("160000", false, false, false, true)]
    [InlineData("040000", false, false, false, false)]
    [InlineData("", false, false, false, false)]
    [InlineData("0100644", false, false, false, false)]
    public void TheModeHelpersFollowTheIndexMode(string mode, bool symlink, bool executable, bool regular, bool submodule)
    {
        IndexEntry entry = new("CLAUDE.md", mode, "e69de29bb2d1d6434b8b29ae775ad8c2e48c5391");

        Assert.Equal(symlink, entry.IsSymlink);
        Assert.Equal(executable, entry.IsExecutable);
        Assert.Equal(regular, entry.IsRegular);
        Assert.Equal(submodule, entry.IsSubmodule);
    }
}
