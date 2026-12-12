using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The window between the check of a name and the open of the file (#1041 item 2), driven through the read's test seam:
/// the checked regular file is swapped for a FIFO, a link, another file, or nothing, right before the open. The open with
/// O_NOFOLLOW and O_NONBLOCK and the comparison of the opened descriptor with the checked name refuse every swap; nothing
/// blocks, nothing is followed, and no byte of the swapped-in file is read.
/// </summary>
public sealed class TreeFileReadSwapTests
{
    private const long Cap = 1024;

    private static TreeFileReadResult ReadSwapped(string file, string root, Action<string> swap)
    {
        TreeFileRead.BetweenCheckAndOpen = swap;
        try
        {
            return TreeFileRead.ReadRegular(file, root, Cap);
        }
        finally
        {
            TreeFileRead.BetweenCheckAndOpen = null;
        }
    }

    [Fact]
    public void AFileSwappedForAFifoAfterTheCheckIsRefusedWithoutBlocking()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the link-safe read is Linux's libc");
        using TempDirectory root = new();
        string file = root.WriteFile("Foo.trx", "<TestRun />");

        TreeFileReadResult read = ReadSwapped(file, root.Path, path =>
        {
            File.Delete(path);
            SpecialFiles.Fifo(path);
        });

        Assert.Equal(TreeFileReadKind.Changed, read.Kind);
        Assert.Equal(0, read.Bytes.Length);
    }

    [Fact]
    public void AFileSwappedForALinkAfterTheCheckIsRefusedAndTheTargetIsNotRead()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the link-safe read is Linux's libc");
        using TempDirectory root = new();
        using TempDirectory outside = new();
        string secret = outside.WriteFile("secret.trx", "SECRET");
        string file = root.WriteFile("Foo.trx", "<TestRun />");

        TreeFileReadResult read = ReadSwapped(file, root.Path, path =>
        {
            File.Delete(path);
            TestLinks.FileLink(path, secret);
        });

        Assert.Equal(TreeFileReadKind.Link, read.Kind);
        Assert.Equal(0, read.Bytes.Length);
    }

    [Fact]
    public void AFileSwappedForAnotherFileAfterTheCheckIsRefusedAsChanged()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the link-safe read is Linux's libc");
        using TempDirectory root = new();
        string file = root.WriteFile("Foo.trx", "<TestRun />");
        string other = root.WriteFile("other.trx", "OTHER");

        TreeFileReadResult read = ReadSwapped(file, root.Path, path => File.Move(other, path, overwrite: true));

        Assert.Equal(TreeFileReadKind.Changed, read.Kind);
        Assert.Equal(0, read.Bytes.Length);
    }

    [Fact]
    public void AFileRemovedAfterTheCheckIsGone()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the link-safe read is Linux's libc");
        using TempDirectory root = new();
        string file = root.WriteFile("Foo.trx", "<TestRun />");

        TreeFileReadResult read = ReadSwapped(file, root.Path, path => File.Delete(path));

        Assert.Equal(TreeFileReadKind.Gone, read.Kind);
    }

    // The anchor itself not there: the root the caller named is gone, and so is every file below it.
    [Fact]
    public void AFileBelowARootThatIsNotThereIsGone()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the link-safe read is Linux's libc");
        using TempDirectory parent = new();
        string root = parent.Combine("no-such-root");

        TreeFileReadResult read = TreeFileRead.ReadRegular(Path.Combine(root, "run", "Foo.trx"), root, Cap);

        Assert.Equal(TreeFileReadKind.Gone, read.Kind);
    }
}
