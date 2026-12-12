using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The dispatch of a failed renameat2 by its errno (NoReplaceMove.MoveAfterRename, N12 S4): EINVAL, ENOSYS and
/// EOPNOTSUPP go on to the link fallback, any other errno is the rename's own answer and link() is never tried.
/// Real file system; the errno is handed in because no test file system answers those three to a renameat2.
/// </summary>
public sealed class NoReplaceMoveDispatchTests
{
    [Theory]
    [InlineData(22)]
    [InlineData(38)]
    [InlineData(95)]
    public void AnUnsupportedRenameGoesToTheLinkFallbackAndMovesTheFile(int errno)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the link fallback is exercised on Linux's file systems");
        using TempDirectory root = new();
        string source = root.WriteFile("report.json.tmp", "NEW");
        string target = root.Combine("report.json");

        TreeWriteRefusal? refusal = NoReplaceMove.MoveAfterRename(errno, source, target);

        Assert.Null(refusal);
        Assert.Equal("NEW", File.ReadAllText(target));
        Assert.False(File.Exists(source));
    }

    [Theory]
    [InlineData(22)]
    [InlineData(38)]
    [InlineData(95)]
    public void AnUnsupportedRenameOntoAStandingFileIsTheLinkFallbacksExistsRefusal(int errno)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the link fallback is exercised on Linux's file systems");
        using TempDirectory root = new();
        string source = root.WriteFile("report.json.tmp", "NEW");
        string target = root.WriteFile("report.json", "OLD");

        TreeWriteRefusal? refusal = NoReplaceMove.MoveAfterRename(errno, source, target);

        Assert.NotNull(refusal);
        Assert.StartsWith(TreeWriteMessages.ExistsReason, refusal.Reason, StringComparison.Ordinal);
        Assert.Equal("OLD", File.ReadAllText(target));
        Assert.Equal("NEW", File.ReadAllText(source));
    }

    [Fact]
    public void AnotherRenameErrnoIsTheRenamesOwnRefusalAndLinkIsNeverTried()
    {
        using TempDirectory root = new();
        string source = root.WriteFile("report.json.tmp", "NEW");
        string target = root.Combine("report.json");

        TreeWriteRefusal? refusal = NoReplaceMove.MoveAfterRename(1, source, target);

        Assert.NotNull(refusal);
        Assert.StartsWith(TreeWriteMessages.WriteReason, refusal.Reason, StringComparison.Ordinal);
        Assert.StartsWith($"the no-replace rename onto {target} failed: ", refusal.Message, StringComparison.Ordinal);
        Assert.Equal("NEW", File.ReadAllText(source));
        Assert.False(File.Exists(target));
    }
}
