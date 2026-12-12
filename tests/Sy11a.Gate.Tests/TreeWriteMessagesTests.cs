using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The one wording of a refused report write (#794, review): the four reasons the last stdout line carries, and the message each
/// refusal names for stderr.
/// </summary>
public sealed class TreeWriteMessagesTests
{
    private static string Sample(string name) => Path.Combine(Path.GetTempPath(), name);

    [Fact]
    public void Link_NamesTheSegmentAndTheLinkReason()
    {
        string path = Sample("artifacts");

        TreeWriteRefusal refusal = TreeWriteMessages.Link(new TreeObstruction(path, path, Unreadable: false));

        Assert.Equal(path + " is a symbolic link; the report would leave the repository through it", refusal.Message);
        Assert.Equal(TreeWriteMessages.LinkReason + ": " + path, refusal.Reason);
        Assert.Equal("a symbolic link stands on the report path inside the repository", TreeWriteMessages.LinkReason);
    }

    [Fact]
    public void Link_NamesTheCallersSpellingAndTheRealPathWhenTheyDiffer()
    {
        string real = Sample("real-artifacts");
        string spelled = Sample("alias-artifacts");

        TreeWriteRefusal refusal = TreeWriteMessages.Link(new TreeObstruction(real, spelled, Unreadable: false));

        string named = spelled + " (resolves to " + real + ")";
        Assert.Equal(named + " is a symbolic link; the report would leave the repository through it", refusal.Message);
        Assert.Equal(TreeWriteMessages.LinkReason + ": " + named, refusal.Reason);
    }

    [Fact]
    public void Unreadable_NamesTheSegmentAndTheUnreadableReason()
    {
        string path = Sample("artifacts");

        TreeWriteRefusal refusal = TreeWriteMessages.Unreadable(new TreeObstruction(path, path, Unreadable: true));

        Assert.Equal("the attributes of " + path + " cannot be read; the run treats it as a link", refusal.Message);
        Assert.Equal(TreeWriteMessages.UnreadableReason + ": " + path, refusal.Reason);
        Assert.Equal("the report path cannot be inspected", TreeWriteMessages.UnreadableReason);
    }

    [Fact]
    public void Directory_KeepsTheMessageAndPutsTheDirectoryReasonBeforeIt()
    {
        TreeWriteRefusal refusal = TreeWriteMessages.Directory("access denied");

        Assert.Equal("access denied", refusal.Message);
        Assert.Equal(TreeWriteMessages.DirectoryReason + ": access denied", refusal.Reason);
        Assert.Equal("the report directory cannot be created", TreeWriteMessages.DirectoryReason);
    }

    [Fact]
    public void Write_KeepsTheMessageAndPutsTheWriteReasonBeforeIt()
    {
        TreeWriteRefusal refusal = TreeWriteMessages.Write("disk full");

        Assert.Equal("disk full", refusal.Message);
        Assert.Equal(TreeWriteMessages.WriteReason + ": disk full", refusal.Reason);
        Assert.Equal("the report file cannot be written", TreeWriteMessages.WriteReason);
    }

    [Theory]
    [InlineData("first\nsecond", "first")]
    [InlineData("first\r\nsecond", "first")]
    [InlineData("first  \nsecond\nthird", "first")]
    [InlineData("first   ", "first")]
    [InlineData("only", "only")]
    public void TheReasonIsTheFirstLineOfAMultiLineMessage(string message, string expectedFirstLine)
    {
        TreeWriteRefusal directory = TreeWriteMessages.Directory(message);
        TreeWriteRefusal write = TreeWriteMessages.Write(message);

        Assert.Equal(TreeWriteMessages.DirectoryReason + ": " + expectedFirstLine, directory.Reason);
        Assert.Equal(TreeWriteMessages.WriteReason + ": " + expectedFirstLine, write.Reason);
        Assert.Equal(message, directory.Message);
        Assert.Equal(message, write.Message);
    }
}
