using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The plain wording of a refused link-safe read (#1220): the one clause the operator-invoked bump and debt commands print
/// after "could not read", and the UTF-8 text with the BOM taken off and reported.
/// </summary>
public sealed class TreeFileReadResultTests
{
    private const long Cap = 2048;

    [Fact]
    public void EveryRefusalHasItsOwnClause()
    {
        Assert.Equal("it is not there", TreeFileReadResult.Gone().RefusalReason(Cap));
        Assert.Equal("/r/a is a symbolic link, and the read does not follow it", TreeFileReadResult.Link("/r/a").RefusalReason(Cap));
        Assert.Equal("it is a FIFO, not a regular file", TreeFileReadResult.NotRegular("a FIFO").RefusalReason(Cap));
        Assert.Equal("it has more than one hard link", TreeFileReadResult.SecondName().RefusalReason(Cap));
        Assert.Equal("it is past the 2048-byte bound of the read", TreeFileReadResult.TooLarge().RefusalReason(Cap));
        Assert.Equal("it changed between its check and its open", TreeFileReadResult.Changed().RefusalReason(Cap));
        Assert.Equal("Permission denied", TreeFileReadResult.Unreadable("Permission denied").RefusalReason(Cap));
        Assert.Equal("no libc", TreeFileReadResult.Unsupported("no libc").RefusalReason(Cap));
        Assert.Equal("it is not spelled below the tree /r the read is bounded to", TreeFileReadResult.OutsideRoot("/r").RefusalReason(Cap));
    }

    [Fact]
    public void AReadFileHasNoRefusalClause()
        => Assert.Empty(TreeFileReadResult.Read("a"u8.ToArray()).RefusalReason(Cap));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheUtf8TextTakesTheBomOffAndReportsIt(bool bom)
    {
        byte[] bytes = bom ? [0xEF, 0xBB, 0xBF, 0x61, 0xC3, 0xA9] : [0x61, 0xC3, 0xA9];

        (string text, bool hasBom) = TreeFileReadResult.Read(bytes).Utf8Text();

        Assert.Equal("aé", text);
        Assert.Equal(bom, hasBom);
    }
}
