using System.Runtime.Versioning;
using System.Text;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The link-safe read of one file of an untrusted tree (#884, #1041, #1044): the way below the root and the file are
/// opened by descriptor with O_NOFOLLOW, the file's name is read without following it before anything is opened, and
/// only a regular file with one name within the bound is read. A planted link, FIFO, hard link or oversized file is
/// refused without being followed or opened; a file that is not there is the one "gone" answer (ENOENT, ENOTDIR), and
/// every other failure is a refusal (#1041 item 3). Real file system, Linux only (the read is Linux's libc).
/// </summary>
public sealed class TreeFileReadTests
{
    private const long Cap = 1024;

    private static void RequireLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the link-safe read is Linux's libc");

    [Fact]
    public void ARegularFileBelowTheRootIsRead()
    {
        RequireLinux();
        using TempDirectory root = new();
        string file = root.WriteFile(Path.Combine("run", "001-Foo", "Foo.trx"), "<TestRun />");

        TreeFileReadResult read = TreeFileRead.ReadRegular(file, root.Path, Cap);

        Assert.Equal(TreeFileReadKind.Read, read.Kind);
        Assert.Equal("<TestRun />", Encoding.UTF8.GetString(read.Bytes.Span));
    }

    [Fact]
    public void AnEmptyRegularFileIsReadAsNoBytes()
    {
        RequireLinux();
        using TempDirectory root = new();
        string file = root.WriteFile("empty.trx", string.Empty);

        TreeFileReadResult read = TreeFileRead.ReadRegular(file, root.Path, Cap);

        Assert.Equal(TreeFileReadKind.Read, read.Kind);
        Assert.Equal(0, read.Bytes.Length);
    }

    // ENOENT and ENOTDIR are the one gone answer: the file is not there, or a file stands where a directory of its way
    // should be.
    [Fact]
    public void AFileThatIsNotThereAndAFileOnTheWayAreGone()
    {
        RequireLinux();
        using TempDirectory root = new();
        string inTheWay = root.WriteFile("run", "a file where the directory should be");

        Assert.Equal(TreeFileReadKind.Gone, TreeFileRead.ReadRegular(root.Combine("missing.trx"), root.Path, Cap).Kind);
        Assert.Equal(TreeFileReadKind.Gone, TreeFileRead.ReadRegular(root.Combine("gone", "x.trx"), root.Path, Cap).Kind);
        Assert.Equal(TreeFileReadKind.Gone, TreeFileRead.ReadRegular(Path.Combine(inTheWay, "x.trx"), root.Path, Cap).Kind);
    }

    // A link at the file is refused by its name's own facts, before anything is opened: the target's bytes never
    // reach the answer, and a dangling link is refused the same way.
    [Fact]
    public void ALinkAtTheFileIsRefusedAndNothingOfTheTargetIsRead()
    {
        RequireLinux();
        using TempDirectory root = new();
        using TempDirectory outside = new();
        string secret = outside.WriteFile("secret.trx", "SECRET");
        string link = root.Combine("Foo.trx");
        TestLinks.FileLink(link, secret);
        string dangling = root.Combine("Dangling.trx");
        TestLinks.FileLink(dangling, outside.Combine("no-such-file"));

        TreeFileReadResult read = TreeFileRead.ReadRegular(link, root.Path, Cap);
        TreeFileReadResult danglingRead = TreeFileRead.ReadRegular(dangling, root.Path, Cap);

        Assert.Equal(TreeFileReadKind.Link, read.Kind);
        Assert.Equal(link, read.Detail);
        Assert.Equal(0, read.Bytes.Length);
        Assert.Equal(TreeFileReadKind.Link, danglingRead.Kind);
    }

    // A link at a directory of the way below the root: the descriptor walk opens every directory below the root with
    // O_NOFOLLOW, so the link is refused at its own segment, whatever the caller's walk saw before.
    [Fact]
    public void ALinkOnTheWayBelowTheRootIsRefusedAtItsSegment()
    {
        RequireLinux();
        using TempDirectory root = new();
        using TempDirectory outside = new();
        _ = outside.WriteFile("Foo.trx", "SECRET");
        string linkedDirectory = root.Combine("run");
        TestLinks.Dir(linkedDirectory, outside.Path);

        TreeFileReadResult read = TreeFileRead.ReadRegular(Path.Combine(linkedDirectory, "Foo.trx"), root.Path, Cap);

        Assert.Equal(TreeFileReadKind.Link, read.Kind);
        Assert.Equal(linkedDirectory, read.Detail);
    }

    // #1220 item 9 (the PR #1202 review's minor 5): a file spelled outside the root is not read at all - neither a
    // file in another tree, nor one whose name only begins with the root's letters, nor one reached through a link
    // to its directory. The row asks only that no bytes come back, so it holds on any kind of refusal.
    [Fact]
    public void AFileSpelledOutsideTheRootIsNotRead()
    {
        RequireLinux();
        using TempDirectory root = new();
        using TempDirectory outside = new();
        string secret = outside.WriteFile("secret.trx", "SECRET");
        string sibling = root.Path + "-sibling";
        _ = Directory.CreateDirectory(sibling);
        string siblingFile = Path.Combine(sibling, "Foo.trx");
        File.WriteAllText(siblingFile, "SECRET");
        string linkedDirectory = outside.Combine("linked");
        TestLinks.Dir(linkedDirectory, root.Path);
        _ = root.WriteFile("Foo.trx", "<TestRun />");
        try
        {
            foreach (string path in new[] { secret, siblingFile, Path.Combine(linkedDirectory, "Foo.trx") })
            {
                TreeFileReadResult read = TreeFileRead.ReadRegular(path, root.Path, Cap);

                Assert.NotEqual(TreeFileReadKind.Read, read.Kind);
                Assert.Equal(0, read.Bytes.Length);
            }
        }
        finally
        {
            Directory.Delete(sibling, recursive: true);
        }
    }

    // The kind of that refusal, and the root itself as the path: the root is no file below the root.
    [Fact]
    public void APathOutsideTheRootOrTheRootItselfIsTheOutsideRootAnswer()
    {
        RequireLinux();
        using TempDirectory root = new();
        using TempDirectory outside = new();
        string secret = outside.WriteFile("secret.trx", "SECRET");

        TreeFileReadResult read = TreeFileRead.ReadRegular(secret, root.Path, Cap);
        TreeFileReadResult self = TreeFileRead.ReadRegular(root.Path, root.Path, Cap);

        Assert.Equal(TreeFileReadKind.OutsideRoot, read.Kind);
        Assert.Equal(TreeFileReadKind.OutsideRoot, self.Kind);
        Assert.Contains("not spelled below the tree", read.RefusalReason(Cap), StringComparison.Ordinal);
    }

    // A link ABOVE the root is the caller's choice and is followed: the anchor is opened by its path.
    [Fact]
    public void ALinkAboveTheRootIsFollowed()
    {
        RequireLinux();
        using TempDirectory realRoot = new();
        using TempDirectory aliases = new();
        _ = realRoot.WriteFile(Path.Combine("run", "Foo.trx"), "<TestRun />");
        string aliasRoot = aliases.Combine("repo");
        TestLinks.Dir(aliasRoot, realRoot.Path);

        TreeFileReadResult read = TreeFileRead.ReadRegular(Path.Combine(aliasRoot, "run", "Foo.trx"), aliasRoot, Cap);

        Assert.Equal(TreeFileReadKind.Read, read.Kind);
    }

    // A FIFO is refused by its kind: the row returning at all is the point — the read never blocks on it.
    [Fact]
    public void AFifoIsRefusedByItsKindWithoutBlocking()
    {
        RequireLinux();
        using TempDirectory root = new();
        string fifo = root.Combine("Foo.trx");
        SpecialFiles.Fifo(fifo);

        TreeFileReadResult read = TreeFileRead.ReadRegular(fifo, root.Path, Cap);

        Assert.Equal(TreeFileReadKind.NotRegular, read.Kind);
        Assert.Equal("a FIFO", read.Detail);
    }

    [Fact]
    public void ADirectoryIsRefusedByItsKind()
    {
        RequireLinux();
        using TempDirectory root = new();
        string directory = Directory.CreateDirectory(root.Combine("Foo.trx")).FullName;

        TreeFileReadResult read = TreeFileRead.ReadRegular(directory, root.Path, Cap);

        Assert.Equal(TreeFileReadKind.NotRegular, read.Kind);
        Assert.Equal("a directory", read.Detail);
    }

    // A hard link: the walk sees no symbolic link, but the file has a second name — a planted file shared with
    // another place — and the read refuses it; the other name is untouched.
    [Fact]
    public void AFileWithASecondNameIsRefused()
    {
        RequireLinux();
        using TempDirectory root = new();
        using TempDirectory outside = new();
        string other = outside.WriteFile("other.trx", "SECRET");
        string planted = root.Combine("Foo.trx");
        SpecialFiles.HardLink(other, planted);

        TreeFileReadResult read = TreeFileRead.ReadRegular(planted, root.Path, Cap);

        Assert.Equal(TreeFileReadKind.SecondName, read.Kind);
        Assert.Equal(0, read.Bytes.Length);
        Assert.Equal("SECRET", File.ReadAllText(other));
    }

    [Fact]
    public void AFilePastTheBoundIsRefusedAndAFileAtTheBoundIsRead()
    {
        RequireLinux();
        using TempDirectory root = new();
        string over = root.WriteFile("over.trx", new string('x', (int)Cap + 1));
        string at = root.WriteFile("at.trx", new string('x', (int)Cap));

        Assert.Equal(TreeFileReadKind.TooLarge, TreeFileRead.ReadRegular(over, root.Path, Cap).Kind);
        Assert.Equal((int)Cap, TreeFileRead.ReadRegular(at, root.Path, Cap).Bytes.Length);
    }

    // #1041 item 3: a file the read may not open is a refusal with the kernel's reason, never the gone answer.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void AFileTheReadMayNotOpenIsUnreadableAndNotGone()
    {
        RequireLinux();
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a privileged process opens a file with mode 000");
        using TempDirectory root = new();
        string file = root.WriteFile("Foo.trx", "<TestRun />");
        File.SetUnixFileMode(file, UnixFileMode.None);

        TreeFileReadResult read = TreeFileRead.ReadRegular(file, root.Path, Cap);

        Assert.Equal(TreeFileReadKind.Unreadable, read.Kind);
        Assert.NotEmpty(read.Detail);
    }

    // #1041 item 3: a directory the read may not search answers EACCES for the name inside it — the read did not
    // happen, and the answer is a refusal, not "the file is not there".
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void AFileInADirectoryTheReadMayNotSearchIsUnreadableAndNotGone()
    {
        RequireLinux();
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a privileged process searches a directory without the search bit");
        using TempDirectory root = new();
        string file = root.WriteFile(Path.Combine("run", "Foo.trx"), "<TestRun />");
        string run = root.Combine("run");
        File.SetUnixFileMode(run, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        try
        {
            TreeFileReadResult read = TreeFileRead.ReadRegular(file, root.Path, Cap);

            Assert.Equal(TreeFileReadKind.Unreadable, read.Kind);
        }
        finally
        {
            File.SetUnixFileMode(run, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // #1041 item 3: a name the kernel refuses as too long (ENAMETOOLONG) is a refusal, not gone.
    [Fact]
    public void ANameTheKernelRefusesIsUnreadableAndNotGone()
    {
        RequireLinux();
        using TempDirectory root = new();

        TreeFileReadResult read = TreeFileRead.ReadRegular(root.Combine(new string('n', 300)), root.Path, Cap);

        Assert.Equal(TreeFileReadKind.Unreadable, read.Kind);
    }

    // The writer's exclusive lock is honoured, the way the BCL's FileShare.Read open honoured it.
    [Fact]
    public void AFileAnotherHandleHoldsExclusivelyIsUnreadable()
    {
        RequireLinux();
        using TempDirectory root = new();
        string file = root.WriteFile("Foo.trx", "<TestRun />");
        using FileStream holder = new(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        TreeFileReadResult read = TreeFileRead.ReadRegular(file, root.Path, Cap);

        Assert.Equal(TreeFileReadKind.Unreadable, read.Kind);
        Assert.Contains("locked", read.Detail, StringComparison.Ordinal);
    }

    // #1220 item 9 changed this contract: a file spelled outside the root used to be anchored at its own directory and
    // read; it is now refused before anything is opened, a regular file and a link alike.
    [Fact]
    public void AFileOrALinkOutsideTheRootIsRefusedAsOutsideTheRoot()
    {
        RequireLinux();
        using TempDirectory root = new();
        using TempDirectory outside = new();
        string file = outside.WriteFile("report.json", "{}");
        string link = outside.Combine("link.json");
        TestLinks.FileLink(link, file);

        Assert.Equal(TreeFileReadKind.OutsideRoot, TreeFileRead.ReadRegular(file, root.Path, Cap).Kind);
        Assert.Equal(TreeFileReadKind.OutsideRoot, TreeFileRead.ReadRegular(link, root.Path, Cap).Kind);
    }
}
