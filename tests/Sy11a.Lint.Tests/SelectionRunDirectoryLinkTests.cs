using System.ComponentModel;
using System.Diagnostics;
using Sy11a.Gate.FileTree;
using Sy11a.Lint.Cli;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The read-back of the .gitignore of the lint directory — the one read around the shared link-safe write of the per-run
/// selection directory (#880's review). It must not follow a link: a link whose target holds the one line the run writes
/// answered "unchanged" (the run wrote nothing, the link was never refused, and git does not ignore a symlinked
/// .gitignore), and a link to a FIFO or to /dev/zero hung or filled the run before any refusal. The link is refused by the
/// shared write instead, with the one wording of every gate, and the target is left as it was. Linux only: the rows need
/// symbolic links, and the FIFO row needs mkfifo.
/// </summary>
public sealed class SelectionRunDirectoryLinkTests : IDisposable
{
    private static readonly DateTimeOffset _now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-gitignore-link-").FullName;

    public SelectionRunDirectoryLinkTests() => _ = Directory.CreateDirectory(Repo);

    private string Repo => Path.Combine(_root, "repo");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // The red row of the #880 review: the read-back followed the link, and
    // the target held the one line the run writes, so the run answered
    // "unchanged" — nothing was written, the link was never refused, and
    // the run directory was not ignored. The link is refused now, with the
    // one wording of every gate, and the target outside the tree is left as
    // it was.
    [Fact]
    public void Create_ForAGitIgnoreLinkWhoseTargetHoldsTheRunLine_IsRefusedWithTheSharedWording()
    {
        RequireSymbolicLinks();
        string target = Path.Combine(_root, "outside-gitignore");
        File.WriteAllText(target, "*\n");
        string gitIgnore = LinkAGitIgnoreTo(target);

        (string _, TreeWriteRefusal? refusal) = SelectionRunDirectory.Create(Repo, Guid.NewGuid().ToString("N"), _now, Repo);

        Assert.NotNull(refusal);
        Assert.Equal($"{gitIgnore} is a symbolic link; the report would leave the repository through it", refusal.Message);
        Assert.Equal("*\n", File.ReadAllText(target));
        Assert.NotNull(new FileInfo(gitIgnore).LinkTarget);
    }

    // The hang of the #880 review: the read-back followed the link, and a
    // link to a FIFO blocks on the open read for ever — the gate hangs
    // before any refusal. The link is refused by the shared write, and the
    // FIFO is never opened: the row ends, which is the proof.
    [Fact]
    public async Task Create_ForAGitIgnoreLinkToAFifo_IsRefusedWithTheSharedWordingAsync()
    {
        RequireSymbolicLinks();
        string fifo = Path.Combine(_root, "fifo");
        await MakeFifoAsync(fifo);
        string gitIgnore = LinkAGitIgnoreTo(fifo);

        (string _, TreeWriteRefusal? refusal) = SelectionRunDirectory.Create(Repo, Guid.NewGuid().ToString("N"), _now, Repo);

        Assert.NotNull(refusal);
        Assert.Equal($"{gitIgnore} is a symbolic link; the report would leave the repository through it", refusal.Message);
        Assert.NotNull(new FileInfo(gitIgnore).LinkTarget);
    }

    // The other shape of the hang: the read-back followed the link, and a
    // link to /dev/zero is an endless stream of zero bytes — the read fills
    // the run's memory before any refusal. The link is refused by the
    // shared write, and the device is never read: the row ends, which is
    // the proof.
    [Fact]
    public void Create_ForAGitIgnoreLinkToDevZero_IsRefusedWithTheSharedWording()
    {
        RequireSymbolicLinks();
        Assert.SkipUnless(File.Exists("/dev/zero"), "/dev/zero is not on this system.");
        string gitIgnore = LinkAGitIgnoreTo("/dev/zero");

        (string _, TreeWriteRefusal? refusal) = SelectionRunDirectory.Create(Repo, Guid.NewGuid().ToString("N"), _now, Repo);

        Assert.NotNull(refusal);
        Assert.Equal($"{gitIgnore} is a symbolic link; the report would leave the repository through it", refusal.Message);
        Assert.NotNull(new FileInfo(gitIgnore).LinkTarget);
    }

    // A FIFO standing where the .gitignore belongs (not a link to one): the
    // read-back reads the name through the gate's link-safe read (#1044), so
    // the FIFO is refused by its kind and never opened — the row ends, which
    // is the proof — and the shared write replaces it with the run's line.
    [Fact]
    public async Task Create_ForAGitIgnoreThatIsAFifo_ReplacesItWithTheRunLineWithoutBlockingAsync()
    {
        RequireSymbolicLinks();
        string lint = Directory.CreateDirectory(Path.Combine(Repo, "artifacts", "sy11a-lint")).FullName;
        string gitIgnore = Path.Combine(lint, ".gitignore");
        await MakeFifoAsync(gitIgnore);

        (string _, TreeWriteRefusal? refusal) = SelectionRunDirectory.Create(Repo, Guid.NewGuid().ToString("N"), _now, Repo);

        Assert.Null(refusal);
        Assert.Equal("*\n", await File.ReadAllTextAsync(gitIgnore, TestContext.Current.CancellationToken));
    }

    // The normal case through the link-safe read: a .gitignore that already
    // holds the run's line is read as unchanged and left alone — the shared
    // write, which would put a fresh file in its place, never runs, so the
    // old timestamp stays.
    [Fact]
    public void Create_ForAnUnchangedGitIgnore_LeavesTheFileAlone()
    {
        RequireSymbolicLinks();
        string lint = Directory.CreateDirectory(Path.Combine(Repo, "artifacts", "sy11a-lint")).FullName;
        string gitIgnore = Path.Combine(lint, ".gitignore");
        File.WriteAllText(gitIgnore, "*\n");
        DateTime old = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(gitIgnore, old);

        (string _, TreeWriteRefusal? refusal) = SelectionRunDirectory.Create(Repo, Guid.NewGuid().ToString("N"), _now, Repo);

        Assert.Null(refusal);
        Assert.Equal(old, File.GetLastWriteTimeUtc(gitIgnore));
        Assert.Equal("*\n", File.ReadAllText(gitIgnore));
    }

    // The .gitignore of the lint directory, a link to `target`; the lint
    // directory is the one the run writes into, so the link stands where
    // the run's own file belongs.
    private string LinkAGitIgnoreTo(string target)
    {
        string lint = Directory.CreateDirectory(Path.Combine(Repo, "artifacts", "sy11a-lint")).FullName;
        string gitIgnore = Path.Combine(lint, ".gitignore");
        _ = File.CreateSymbolicLink(gitIgnore, target);
        return gitIgnore;
    }

    // #601: a .gitignore with a second name is refused, content unchanged or
    // not - the symlink walk does not see a hard link, and the unchanged
    // test would otherwise answer "fine" for it. The hard link is made by
    // ln, as .NET has no managed way to create one.
    [Theory]
    [InlineData("*\n")]
    [InlineData("other\n")]
    public async Task Create_ForAHardLinkedGitIgnore_IsRefusedAndTheOtherNameIsUntouchedAsync(string content)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The hard-link count is read on Linux.");
        string lint = Directory.CreateDirectory(Path.Combine(Repo, "artifacts", "sy11a-lint")).FullName;
        string other = Path.Combine(_root, "other-name.txt");
        await File.WriteAllTextAsync(other, content, TestContext.Current.CancellationToken);
        string gitIgnore = Path.Combine(lint, ".gitignore");
        ProcessStartInfo startInfo = ChildProcess.StartInfo("ln", workingDirectory: null, [other, gitIgnore]);
        (int exitCode, _, string error) = await ChildProcess.RunToEndAsync(
            startInfo, "ln", TierTimeout.CommandBound, TestContext.Current.CancellationToken);
        Assert.True(exitCode is 0, "ln failed: " + error);

        (string _, TreeWriteRefusal? refusal) = SelectionRunDirectory.Create(Repo, Guid.NewGuid().ToString("N"), _now, Repo);

        Assert.NotNull(refusal);
        Assert.Contains("hard link", refusal.Reason, StringComparison.Ordinal);
        Assert.Contains(gitIgnore, refusal.Message, StringComparison.Ordinal);
        Assert.Equal(content, await File.ReadAllTextAsync(other, TestContext.Current.CancellationToken));
    }

    private static void RequireSymbolicLinks() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Creating symbolic links needs Linux (Windows needs a privilege).");

    // .NET has no managed way to create a FIFO, so the row's FIFO is made by
    // mkfifo; a system without it skips the row. BumpCommandTests' FIFO row
    // uses it too.
    internal static async Task MakeFifoAsync(string path)
    {
        try
        {
            ProcessStartInfo startInfo = ChildProcess.StartInfo("mkfifo", workingDirectory: null, [path]);
            (int exitCode, _, string error) = await ChildProcess.RunToEndAsync(
                startInfo, "mkfifo", TierTimeout.CommandBound, TestContext.Current.CancellationToken);
            Assert.SkipWhen(exitCode is not 0, "mkfifo failed: " + error);
        }
        catch (Win32Exception ex)
        {
            Assert.Skip("mkfifo is not available: " + ex.Message);
        }
    }
}
