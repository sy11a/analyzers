using System.Text;
using Sy11a.Docs.Repository;
using Sy11a.Docs.Rules;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The read-only view of a repository (case 0009 R-005, scenario S-1): the entries are the ones of the git index, with the index modes,
/// whatever the working tree holds.
/// </summary>
public sealed class RepositorySnapshotTests
{
    private const string ZeroObject = "e69de29bb2d1d6434b8b29ae775ad8c2e48c5391";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The probe answers yes for every one of the paths in the first list and no for every one in the second.
    private static void AssertProbe(Func<string, bool> probe, string[] yes, string[] no)
    {
        Assert.All(yes, path => Assert.True(probe(path)));
        Assert.All(no, path => Assert.False(probe(path)));
    }

    private static IndexEntry Tracked(RepositorySnapshot snapshot, string path)
    {
        Assert.True(snapshot.TryGetEntry(path, out IndexEntry? entry));
        return entry;
    }

    [Fact]
    public async Task S1_ASymlinkEntryIsReadFromTheBlobWhileTheDiskHoldsANineByteFileAsync()
    {
        using GitFixture fixture = await GitFixture.CreateWithClaudePointerAsync();

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();

        Assert.Equal(9, new FileInfo(Path.Combine(fixture.Root, "CLAUDE.md")).Length);
        Assert.True(snapshot.TryGetEntry("CLAUDE.md", out IndexEntry? claude));
        Assert.True(claude.IsSymlink);
        Assert.False(claude.IsRegular);
        Assert.Equal("120000", claude.Mode);
        Assert.Equal("AGENTS.md", await snapshot.ReadTextAsync(claude, Token));
        Assert.True(snapshot.TryGetEntry("AGENTS.md", out IndexEntry? agents));
        Assert.False(agents.IsSymlink);
    }

    [Fact]
    public async Task ASymlinkEntryIsReadFromTheBlobEvenWhenTheDiskFileSaysSomethingElseAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        _ = await fixture.TrackAsAsync("120000", "CLAUDE.md", "AGENTS.md");
        _ = fixture.Write("CLAUDE.md", "something else entirely");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();
        Assert.Equal("AGENTS.md", await snapshot.ReadTextAsync(Tracked(snapshot, "CLAUDE.md"), Token));
    }

    [Fact]
    public async Task OnlyTrackedFilesAreEntriesAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("tracked.md=tracked", "docs/guide/page.md=page");
        fixture.WriteAll("untracked.md=untracked", ".gitignore=ignored.md\nbuild/\n", "ignored.md=ignored", "build/out.md=ignored");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();

        Assert.Equal(["docs/guide/page.md", "tracked.md"], snapshot.Entries.Select(e => e.Path), StringComparer.Ordinal);
        AssertProbe(path => snapshot.IsTracked(path), ["tracked.md"], ["untracked.md", "ignored.md", ".gitignore", "build/out.md"]);
        Assert.False(snapshot.TryGetEntry("untracked.md", out IndexEntry? missing));
        Assert.Null(missing);
    }

    [Fact]
    public async Task AFileTrackedAndThenIgnoredStaysAnEntryAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("notes.md=notes");
        _ = fixture.Write(".gitignore", "notes.md\n");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();

        AssertProbe(path => snapshot.IsTracked(path), ["notes.md"], []);
    }

    [Fact]
    public async Task ADirectoryIsTrackedWhenTheIndexHoldsFilesUnderItAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("docs/guide/page.md=page", "top.md=top");
        _ = fixture.Write("empty/untracked.md", "x");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();

        AssertProbe(path => snapshot.IsTrackedDirectory(path), ["docs", "docs/", "docs/guide", string.Empty], ["empty", "docs/guide/page.md", "top.md", "Docs", "doc"]);
    }

    [Fact]
    public async Task TheRootIsADirectoryOnlyWhenTheIndexHoldsSomethingAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();

        Assert.Empty(snapshot.Entries);
        AssertProbe(path => snapshot.IsTrackedDirectory(path), [], [string.Empty]);
    }

    [Fact]
    public async Task NamesAreComparedCaseSensitivelyAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("docs/Reference/Index.md=index");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();

        AssertProbe(path => snapshot.IsTracked(path), ["docs/Reference/Index.md"], ["docs/reference/index.md", "docs/Reference/index.md"]);
        Assert.False(snapshot.TryGetEntry("DOCS/Reference/Index.md", out _));
    }

    [Fact]
    public async Task TheModesOfTheIndexAreKeptAndTheEntriesAreSortedByOrdinalPathAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("a-file.md=a", "B-file.md=b", "docs/z.md=z", "docs.md=d");
        _ = await fixture.TrackAsAsync("100755", "scripts/run.sh", "#!/bin/sh\n");
        _ = await fixture.TrackAsAsync("120000", "link.md", "a-file.md");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();

        Assert.Equal(["B-file.md", "a-file.md", "docs.md", "docs/z.md", "link.md", "scripts/run.sh"], snapshot.Entries.Select(e => e.Path), StringComparer.Ordinal);
        Assert.True(snapshot.TryGetEntry("scripts/run.sh", out IndexEntry? script));
        Assert.True(script.IsExecutable);
        Assert.True(script.IsRegular);
        Assert.True(snapshot.TryGetEntry("a-file.md", out IndexEntry? plain));
        Assert.False(plain.IsExecutable);
        Assert.True(plain.IsRegular);
        Assert.Equal(40, plain.ObjectId.Length);
    }

    [Fact]
    public async Task ASubmoduleEntryIsAGitlinkAndNotAFileAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("README.md=readme");
        _ = await fixture.GitAsync("update-index", "--add", "--cacheinfo", "160000," + ZeroObject + ",vendor/lib");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();

        Assert.True(snapshot.TryGetEntry("vendor/lib", out IndexEntry? entry));
        Assert.True(entry.IsSubmodule);
        Assert.False(entry.IsRegular);
        _ = await Assert.ThrowsAsync<InvalidOperationException>(async () => await snapshot.ReadTextAsync(entry, Token));
        _ = await Assert.ThrowsAsync<InvalidOperationException>(async () => await snapshot.ReadBytesAsync(entry, Token));
    }

    [Fact]
    public async Task APathWithASpaceOrANonAsciiCharacterIsListedAsItIsAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("docs/my notes/grüße é.md=x", "tab\tname.md=y");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();

        AssertProbe(path => snapshot.IsTracked(path), ["docs/my notes/grüße é.md", "tab\tname.md"], []);
        AssertProbe(path => snapshot.IsTrackedDirectory(path), ["docs/my notes"], []);
    }

    [Fact]
    public async Task TheRootIsTheTopLevelOfTheRepositoryWhenTheStartIsASubdirectoryAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("docs/guide/page.md=page", "top.md=top");
        string subdirectory = Path.Combine(fixture.Root, "docs", "guide");

        RepositorySnapshot snapshot = await RepositorySnapshot.LoadAsync(subdirectory, Token);

        Assert.Equal(Path.GetFullPath(fixture.Root), Path.GetFullPath(snapshot.Root));
        Assert.Equal(["docs/guide/page.md", "top.md"], snapshot.Entries.Select(e => e.Path), StringComparer.Ordinal);
    }

    [Fact]
    public async Task AStartDirectoryEqualToTheRootIsHeldAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("docs/guide/page.md=page");

        RepositorySnapshot snapshot = await RepositorySnapshot.LoadAsync(fixture.Root, Token);

        Assert.Equal(Path.GetFullPath(fixture.Root), Path.GetFullPath(snapshot.Root));
        Assert.Equal(["docs/guide/page.md"], snapshot.Entries.Select(e => e.Path), StringComparer.Ordinal);
    }

    [Fact]
    public async Task AStartDirectoryDeepInsideTheRootIsHeldAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("docs/guide/deep/page.md=page");
        string startDirectory = Path.Combine(fixture.Root, "docs", "guide", "deep");

        RepositorySnapshot snapshot = await RepositorySnapshot.LoadAsync(startDirectory, Token);

        Assert.Equal(Path.GetFullPath(fixture.Root), Path.GetFullPath(snapshot.Root));
        Assert.Equal(["docs/guide/deep/page.md"], snapshot.Entries.Select(e => e.Path), StringComparer.Ordinal);
    }

    // The start directory named through a symlink to the root: git answers the real path (it works from the physical
    // working directory) while the spelling is the lexical one, so the guard resolves both sides before the compare (#1005).
    [Fact]
    public async Task AStartDirectoryNamedThroughASymlinkIsHeldAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("docs/guide/page.md=page");
        using TempDirectory holder = new();
        string alias = holder.Combine("alias");
        TestLinks.Dir(alias, fixture.Root);

        RepositorySnapshot snapshot = await RepositorySnapshot.LoadAsync(Path.Combine(alias, "docs", "guide"), Token);

        Assert.Equal(Path.GetFullPath(fixture.Root), Path.GetFullPath(snapshot.Root));
        Assert.Equal(["docs/guide/page.md"], snapshot.Entries.Select(e => e.Path), StringComparer.Ordinal);
    }

    // The crafted gitfile shape of the issue (#1005): a `core.worktree` that points at a directory not holding the
    // start directory, so the root git names is no root of the check.
    [Fact]
    public async Task ARepositoryRootThatDoesNotHoldTheStartDirectoryHasNoSnapshotAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("docs/page.md=page");
        using TempDirectory elsewhere = new();
        _ = await fixture.GitAsync("config", "core.worktree", elsewhere.Path);

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(
            async () => await RepositorySnapshot.LoadAsync(Path.Combine(fixture.Root, "docs"), Token));

        Assert.Null(exception.ExitCode);
        Assert.Equal(["rev-parse", "--show-toplevel"], exception.Arguments, StringComparer.Ordinal);
        Assert.Contains("git named a repository root that does not hold the start directory", exception.Message, StringComparison.Ordinal);
    }

    // A start directory that is not on the disk: git cannot even run in it, so the failure is
    // the start of the process, before any answer of git and before the guard (#1005). The
    // guard never sees a start directory whose spelling resolves to nothing.
    [Fact]
    public async Task AStartDirectoryThatIsNotOnTheDiskHasNoSnapshotAsync()
    {
        using TempDirectory holder = new();
        string missing = holder.Combine("no-such-directory");

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(
            async () => await RepositorySnapshot.LoadAsync(missing, Token));

        Assert.Null(exception.ExitCode);
        Assert.Equal(["rev-parse", "--show-toplevel"], exception.Arguments, StringComparer.Ordinal);
        Assert.Contains("git could not be started", exception.Message, StringComparison.Ordinal);
    }

    // A worktree git cannot resolve — one named through a link that points at itself: git
    // refuses to name a root it cannot resolve and dies before it answers, so the guard
    // never sees a root that resolves to no real path (#1005). The fail-closed arm of the
    // guard stands for the day git's answer and the file system disagree.
    [Fact]
    public async Task AWorktreeNamedThroughALinkCycleIsRefusedByGitItselfAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("docs/page.md=page");
        using TempDirectory holder = new();
        string cycle = holder.Combine("cycle");
        TestLinks.Dir(cycle, cycle);
        _ = await fixture.GitAsync("config", "core.worktree", cycle);

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(
            async () => await RepositorySnapshot.LoadAsync(Path.Combine(fixture.Root, "docs"), Token));

        _ = Assert.NotNull(exception.ExitCode);
        Assert.NotEqual(0, exception.ExitCode);
        Assert.Equal(["rev-parse", "--show-toplevel"], exception.Arguments, StringComparer.Ordinal);
        Assert.NotEmpty(exception.StandardError);
    }

    // The case counts only where the file system tells it apart: on Linux a worktree spelled
    // `Docs` names another directory than the real `docs`, and the root git names does not
    // hold the start directory (#1005). Where the file system ignores the case the two
    // spellings name one directory, so the row runs only where the case counts.
    [Fact]
    public async Task ARootSpelledWithAnotherCaseThanTheStartDirectoryHasNoSnapshotWhereTheCaseCountsAsync()
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(),
            "the file system ignores the case, so the differently spelled worktree is the repository itself");
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("docs/page.md=page");
        _ = Directory.CreateDirectory(Path.Combine(fixture.Root, "Docs"));
        _ = await fixture.GitAsync("config", "core.worktree", Path.Combine(fixture.Root, "Docs"));

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(
            async () => await RepositorySnapshot.LoadAsync(Path.Combine(fixture.Root, "docs"), Token));

        Assert.Null(exception.ExitCode);
        Assert.Equal(["rev-parse", "--show-toplevel"], exception.Arguments, StringComparer.Ordinal);
        Assert.Contains("git named a repository root that does not hold the start directory", exception.Message, StringComparison.Ordinal);
    }

    // The gitfile road measured (#1005): a `.git` file in a plain start directory that names
    // the `.git` directory of another repository still makes git name the start directory
    // itself as the root — the directory that holds the gitfile is the worktree git
    // discovers — so the guard holds the start and the refuse does not fire. Containment is
    // the contract, no more.
    [Fact]
    public async Task AStartDirectoryWhoseGitfileNamesAnotherRepositoryIsHeldAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("docs/page.md=page");
        using GitFixture elsewhere = await GitFixture.CreateTrackingAsync("README.md=readme");
        string start = Path.Combine(fixture.Root, "nested");
        _ = Directory.CreateDirectory(start);
        await File.WriteAllTextAsync(Path.Combine(start, ".git"), "gitdir: " + Path.Combine(elsewhere.Root, ".git") + "\n", Token);

        RepositorySnapshot snapshot = await RepositorySnapshot.LoadAsync(start, Token);

        Assert.Equal(Path.GetFullPath(start), Path.GetFullPath(snapshot.Root));
    }

    [Fact]
    public async Task ARegularFileIsReadFromTheWorkingTreeAndADeletedOneFromTheBlobAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("kept.md=indexed text", "gone/deleted.md=blob text");
        _ = fixture.Write("kept.md", "edited text");
        File.Delete(Path.Combine(fixture.Root, "gone", "deleted.md"));
        Directory.Delete(Path.Combine(fixture.Root, "gone"));

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();

        Assert.Equal("edited text", await snapshot.ReadTextAsync(Tracked(snapshot, "kept.md"), Token));
        Assert.Equal("blob text", await snapshot.ReadTextAsync(Tracked(snapshot, "gone/deleted.md"), Token));
    }

    // The bytes of a file as the working tree holds them: a UTF-8 BOM, then text, then two bytes that are no UTF-8 at all.
    private static readonly byte[] _bomAndInvalid = [0xEF, 0xBB, 0xBF, (byte)'h', (byte)'i', 0xFF, 0xFE, (byte)'\n'];

    // Writes the bytes to the working tree, stages them and returns the snapshot.
    private static async Task<RepositorySnapshot> TrackBytesAsync(GitFixture fixture, string path, byte[] bytes)
    {
        await File.WriteAllBytesAsync(Path.Combine(fixture.Root, path), bytes, Token);
        _ = await fixture.GitAsync("add", "--", path);
        return await fixture.SnapshotAsync();
    }

    [Fact]
    public async Task ReadBytesGivesTheExactBytesOfTheWorkingTreeFile_bomAndInvalidUtf8IncludedAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        RepositorySnapshot snapshot = await TrackBytesAsync(fixture, "bom.md", _bomAndInvalid);
        byte[] edited = [0xEF, 0xBB, 0xBF, 0xC3, 0x28, (byte)'z'];
        await File.WriteAllBytesAsync(Path.Combine(fixture.Root, "bom.md"), edited, Token);

        Assert.Equal(edited, await snapshot.ReadBytesAsync(Tracked(snapshot, "bom.md"), Token));
    }

    [Fact]
    public async Task ReadBytesGivesTheExactBytesOfTheBlobWhenTheWorkingTreeFileIsDeletedAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        RepositorySnapshot snapshot = await TrackBytesAsync(fixture, "gone.md", _bomAndInvalid);
        File.Delete(Path.Combine(fixture.Root, "gone.md"));

        Assert.Equal(_bomAndInvalid, await snapshot.ReadBytesAsync(Tracked(snapshot, "gone.md"), Token));
    }

    [Fact]
    public async Task ReadBytesOfASymlinkEntryGivesTheBytesOfTheTargetBlobWhateverTheDiskHoldsAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        _ = await fixture.TrackAsAsync("120000", "CLAUDE.md", "AGENTS.md");
        _ = fixture.Write("CLAUDE.md", "something else entirely");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();
        Assert.Equal("AGENTS.md"u8.ToArray(), await snapshot.ReadBytesAsync(Tracked(snapshot, "CLAUDE.md"), Token));
    }

    [Fact]
    public async Task ReadBytesOfAnEmptyFileIsAnEmptyArrayAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        RepositorySnapshot snapshot = await TrackBytesAsync(fixture, "empty.md", []);

        Assert.Equal(0, (await snapshot.ReadBytesAsync(Tracked(snapshot, "empty.md"), Token)).Length);
        Assert.Equal(string.Empty, await snapshot.ReadTextAsync(Tracked(snapshot, "empty.md"), Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadTextDropsAUtf8BomFromTheWorkingTreeFileAndFromTheBlobAsync(bool deleted)
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        RepositorySnapshot snapshot = await TrackBytesAsync(fixture, "bom.md", [0xEF, 0xBB, 0xBF, (byte)'o', (byte)'k']);
        if (deleted)
        {
            File.Delete(Path.Combine(fixture.Root, "bom.md"));
        }

        Assert.Equal("ok", await snapshot.ReadTextAsync(Tracked(snapshot, "bom.md"), Token));
    }

    // Text is UTF-8 whatever the bytes say: a UTF-16 LE byte order mark is two invalid UTF-8 bytes, not a switch to UTF-16.
    [Fact]
    public async Task ReadTextOfAUtf16FileIsTheUtf8DecodingOfItsBytesAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        byte[] utf16 = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("hi")];
        RepositorySnapshot snapshot = await TrackBytesAsync(fixture, "wide.md", utf16);

        string text = await snapshot.ReadTextAsync(Tracked(snapshot, "wide.md"), Token);

        Assert.Equal(Encoding.UTF8.GetString(utf16), text);
        Assert.NotEqual("hi", text, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ATrackedFileAtTheTopAndDeepInTheTreeIsReadFromTheWorkingTreeAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("top.md=indexed top", "docs/guide/deep/page.md=indexed page");
        _ = fixture.Write("top.md", "edited top");
        _ = fixture.Write("docs/guide/deep/page.md", "edited page");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();

        Assert.Equal("edited top", await snapshot.ReadTextAsync(Tracked(snapshot, "top.md"), Token));
        Assert.Equal("edited page", await snapshot.ReadTextAsync(Tracked(snapshot, "docs/guide/deep/page.md"), Token));
    }

    // The start directory as the caller wrote it: with a trailing separator, or with '.' and '..' segments. The root is the one git names,
    // so the full path of a tracked file still names the index path and the working tree is read.
    [Theory]
    [InlineData("{root}/")]
    [InlineData("{root}/.")]
    [InlineData("{root}/./docs/..")]
    [InlineData("{root}/docs/guide/../")]
    [InlineData("{root}/docs/./guide")]
    public async Task AStartDirectoryWrittenWithoutNormalisationStillReadsTheWorkingTreeAsync(string start)
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("docs/guide/page.md=indexed page", "top.md=indexed top");
        _ = fixture.Write("docs/guide/page.md", "edited page");
        _ = fixture.Write("top.md", "edited top");
        string startDirectory = start.Replace("{root}", fixture.Root, StringComparison.Ordinal).Replace('/', Path.DirectorySeparatorChar);

        RepositorySnapshot snapshot = await RepositorySnapshot.LoadAsync(startDirectory, Token);

        Assert.Equal("edited page", await snapshot.ReadTextAsync(Tracked(snapshot, "docs/guide/page.md"), Token));
        Assert.Equal("edited top", await snapshot.ReadTextAsync(Tracked(snapshot, "top.md"), Token));
    }

    // A trailing dot or space is part of a file name where the system keeps it: the full path names the index path segment for segment.
    [Theory]
    [InlineData("page.md.")]
    [InlineData("page.md ")]
    [InlineData("docs./page.md")]
    [InlineData("docs /page.md")]
    public async Task ANameWithATrailingDotOrSpaceIsReadFromTheWorkingTreeWhereTheSystemKeepsItAsync(string name)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows drops a trailing dot or space of a segment");
        using GitFixture fixture = await GitFixture.CreateTrackingAsync(name + "=indexed text");
        _ = fixture.Write(name, "edited text");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();
        Assert.Equal("edited text", await snapshot.ReadTextAsync(Tracked(snapshot, name), Token));
    }

    // Windows drops the trailing dot or space when it makes the path full: the index path would open another file, so the blob is read.
    [Theory]
    [InlineData("page.md.", "page.md")]
    [InlineData("page.md ", "page.md")]
    [InlineData("docs./page.md", "docs/page.md")]
    public async Task ANameWhoseFullPathDropsATrailingDotOrSpaceIsReadFromTheBlobAsync(string indexPath, string diskPath)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows drops a trailing dot or space of a segment");
        using GitFixture fixture = await GitFixture.CreateAsync();
        _ = fixture.Write(diskPath, "disk content");
        await fixture.WriteRawIndexEntryAsync(indexPath, "indexed text");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();
        Assert.Equal("indexed text", await snapshot.ReadTextAsync(Tracked(snapshot, indexPath), Token));
    }

    // A reserved device name names no file: on the disk the name opens the device itself (the console blocks, the null device is
    // empty), so the entry is read from the blob the index names.
    [Theory]
    [InlineData("docs/CON")]
    [InlineData("docs/nul.md")]
    public async Task AReservedDeviceNameIsReadFromTheBlobAndNotFromTheDeviceAsync(string indexPath)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the reserved device names are names of Windows");
        using GitFixture fixture = await GitFixture.CreateAsync();

        // The directory of the device name is on the disk, so the full path of the entry names the device and not a file that is missing.
        _ = fixture.Write("docs/keep.md", "the disk holds the directory of the device name");
        await fixture.WriteRawIndexEntryAsync(indexPath, "indexed text");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();

        // The bound turns a read that blocks on the device into a failure of the row, and not into a hung run.
        string text = await snapshot.ReadTextAsync(Tracked(snapshot, indexPath), Token).WaitAsync(TimeSpan.FromSeconds(30), TimeProvider.System, Token);

        Assert.Equal("indexed text", text);
    }

    // A name beside a reserved device name is a legal name: `LPT10` is none of the device names, so the entry is read from the
    // working tree. The row is the boundary of the refusal: a refusal that reaches one name too far would refuse a legal file.
    [Fact]
    public async Task ALegalNameBesideAReservedDeviceNameIsReadFromTheWorkingTreeAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the reserved device names are names of Windows");
        using GitFixture fixture = await GitFixture.CreateAsync();

        // The disk holds a text of its own, so the read that names the disk is told apart from the read that names the blob.
        _ = fixture.Write("docs/lpt10.md", "the disk holds the legal neighbour");
        await fixture.WriteRawIndexEntryAsync("docs/lpt10.md", "indexed text");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();

        Assert.Equal("the disk holds the legal neighbour", await snapshot.ReadTextAsync(Tracked(snapshot, "docs/lpt10.md"), Token));
    }

    // The trailing-dot form of a device name is a device name: Win32 drops the trailing dot of the name, so `CON.` opens the console
    // and the entry is read from the blob the index names.
    [Fact]
    public async Task AReservedDeviceNameWithATrailingDotIsReadFromTheBlobAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the reserved device names are names of Windows");
        using GitFixture fixture = await GitFixture.CreateAsync();

        // The directory of the device name is on the disk, so the full path of the entry names the device and not a file that is missing.
        _ = fixture.Write("docs/keep.md", "the disk holds the directory of the device name");
        await fixture.WriteRawIndexEntryAsync("docs/CON.", "indexed text");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();

        // The bound turns a read that blocks on the device into a failure of the row, and not into a hung run.
        string text = await snapshot.ReadTextAsync(Tracked(snapshot, "docs/CON."), Token).WaitAsync(TimeSpan.FromSeconds(30), TimeProvider.System, Token);

        Assert.Equal("indexed text", text);
    }

    [Fact]
    public async Task ABlobWithAByteOrderMarkIsReadWithoutItAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        _ = await fixture.TrackAsAsync("120000", "CLAUDE.md", "\uFEFFAGENTS.md");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();
        Assert.Equal("AGENTS.md", await snapshot.ReadTextAsync(Tracked(snapshot, "CLAUDE.md"), Token));
    }

    [Fact]
    public async Task AnInventoryHoldsTheAiItemsOfTheIndexSortedByPathAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync(
            "docs/reference/index.md=index",
            "docs/reference/page.md=page",
            "docs/decisions/0001-x.md=decision",
            "src/Program.cs=class P {}",
            "AGENTS.md=agents");
        _ = await fixture.TrackAsAsync("120000", "CLAUDE.md", "AGENTS.md");
        _ = fixture.Write("CLAUDE.local.md", "untracked, not an item");
        await fixture.TrackAllAsync("sub/CLAUDE.local.md=tracked personal file");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();
        IReadOnlyDictionary<string, AiCollection> withRoot = await AiInventory.BuildAsync(
            snapshot,
            KnowledgeRoot.Detect(snapshot, setting: null),
            EntryFiles.OpencodeNames,
            Token);
        IReadOnlyDictionary<string, AiCollection> withoutRoot = await AiInventory.BuildAsync(
            snapshot,
            knowledgeRoot: null,
            EntryFiles.OpencodeNames,
            Token);

        Assert.Equal(
            ["AGENTS.md", "CLAUDE.md", "docs/decisions/0001-x.md", "docs/reference/index.md", "docs/reference/page.md", "sub/CLAUDE.local.md"],
            withRoot.Keys,
            StringComparer.Ordinal);
        Assert.Equal(AiCollection.Knowledge, withRoot["docs/reference/page.md"]);
        Assert.Equal(AiCollection.Decision, withRoot["docs/decisions/0001-x.md"]);
        Assert.Equal(AiCollection.ClaudeLocal, withRoot["sub/CLAUDE.local.md"]);
        Assert.Equal(AiCollection.EntryFile, withRoot["CLAUDE.md"]);
        Assert.False(withoutRoot.ContainsKey("docs/reference/page.md"));
        Assert.Equal(4, withoutRoot.Count);
    }

    [Fact]
    public async Task TheInventoryTakesTheFilesUnderEveryTrackedSkillFileAndNothingUnderASkillsFolderWithoutOneAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync(
            "plugins/x/skills/y/SKILL.md=skill",
            "plugins/x/skills/y/ref/a.md=reference",
            "plugins/x/skills/y/ref/deep/run.sh=script",
            ".opencode/skills/z/SKILL.md=skill",
            ".opencode/skills/z/template.txt=template",
            "skills/README.md=a product folder",
            "skills/review/checklist.md=a product folder",
            "plugins/x/skills/other/ref/b.md=no skill file here",
            "SKILL.md=root skill",
            "src/Program.cs=class P {}");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();
        IReadOnlyDictionary<string, AiCollection> items = await AiInventory.BuildAsync(
            snapshot,
            knowledgeRoot: null,
            EntryFiles.OpencodeNames,
            Token);

        Assert.Equal(
            [
                ".opencode/skills/z/SKILL.md",
                ".opencode/skills/z/template.txt",
                "SKILL.md",
                "plugins/x/skills/y/SKILL.md",
                "plugins/x/skills/y/ref/a.md",
                "plugins/x/skills/y/ref/deep/run.sh",
            ],
            items.Keys,
            StringComparer.Ordinal);
        Assert.All(items.Values, collection => Assert.Equal(AiCollection.Skill, collection));
    }

    [Fact]
    public async Task AGitlinkIsNotAnAiItemAndMakesNoSkillDirectoryAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync(
            "docs/reference/index.md=index",
            "pkg/ref.txt=beside a gitlink named SKILL.md",
            "src/Program.cs=class P {}");
        foreach (string gitlink in new[] { "sub/CLAUDE.md", "docs/reference/mod.md", ".claude/skills/x/SKILL.md", "pkg/SKILL.md" })
        {
            _ = await fixture.TrackAsAsync("160000", gitlink, "not a commit");
        }

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();
        IReadOnlyDictionary<string, AiCollection> items = await AiInventory.BuildAsync(
            snapshot,
            "docs/reference/index.md",
            EntryFiles.OpencodeNames,
            Token);

        Assert.Equal(["docs/reference/index.md"], items.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ARootIndexMakesEveryTrackedMarkdownFileKnowledgeButNotAGitlinkAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("index.md=index", "notes/a.md=a", "SKILL.md=skill", "src/Program.cs=class P {}");
        _ = await fixture.TrackAsAsync("160000", "vendor/lib.md", "not a commit");

        IReadOnlyDictionary<string, AiCollection> items = await AiInventory.BuildAsync(
            await fixture.SnapshotAsync(),
            "index.md",
            EntryFiles.OpencodeNames,
            Token);

        Assert.Equal(["SKILL.md", "index.md", "notes/a.md"], items.Keys, StringComparer.Ordinal);
        Assert.Equal(AiCollection.Skill, items["SKILL.md"]);
        Assert.Equal(AiCollection.Knowledge, items["notes/a.md"]);
    }

    [Theory]
    [InlineData("docs/okf/index.md")]
    [InlineData("docs/reference/index.md")]
    [InlineData("docs/reference/README.md")]
    public async Task TheKnowledgeRootIsDetectedFromEachTrackedIndexFileOfR033Async(string tracked)
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync(tracked + "=index");

        Assert.Equal(tracked, KnowledgeRoot.Detect(await fixture.SnapshotAsync(), setting: null));
    }

    [Fact]
    public async Task TheFirstIndexFileInTheOrderOfR033WinsAndTheSettingBeatsAllAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("docs/reference/README.md=readme", "docs/reference/index.md=index");

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();
        Assert.Equal("docs/reference/index.md", KnowledgeRoot.Detect(snapshot, setting: null));
        Assert.Equal("docs/other", KnowledgeRoot.Detect(snapshot, setting: "docs/other"));

        await fixture.TrackAllAsync("docs/okf/index.md=okf");
        Assert.Equal("docs/okf/index.md", KnowledgeRoot.Detect(await fixture.SnapshotAsync(), setting: null));
    }

    [Fact]
    public async Task AnUntrackedIndexFileIsNoKnowledgeRootAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("README.md=readme");
        _ = fixture.Write("docs/reference/index.md", "untracked");

        Assert.Null(KnowledgeRoot.Detect(await fixture.SnapshotAsync(), setting: null));
    }

    [Fact]
    public async Task ADirectoryThatIsNoRepositoryHasNoSnapshotAsync()
    {
        using TempDirectory directory = new();
        _ = directory.WriteFile("README.md", "not a repository");

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(async () => await RepositorySnapshot.LoadAsync(directory.Path, Token));

        _ = Assert.NotNull(exception.ExitCode);
        Assert.NotEqual(0, exception.ExitCode);
        Assert.Equal(["rev-parse", "--show-toplevel"], exception.Arguments, StringComparer.Ordinal);
        Assert.NotEmpty(exception.StandardError);
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task AFsmonitorCommandOfTheCheckoutIsNotRunWhenTheSnapshotIsLoadedAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fsmonitor hook is a POSIX shell script.");
        using TempDirectory hookDirectory = new();
        string marker = hookDirectory.Combine("fired.txt");
        string hook = hookDirectory.WriteFile("hook.sh", "#!/bin/sh\n: > '" + marker + "'\n");
        File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("README.md=# Readme\n");
        _ = await fixture.GitAsync("config", "core.fsmonitor", hook);

        RepositorySnapshot snapshot = await fixture.SnapshotAsync();

        AssertProbe(path => snapshot.IsTracked(path), ["README.md"], []);
        Assert.False(File.Exists(marker), "the fsmonitor command of the checkout ran during the snapshot load");

        // The control: plain git in the same checkout does run the hook, so the assertion above can detect it.
        _ = await fixture.GitAsync("ls-files", "--modified");
        Assert.True(File.Exists(marker), "plain git does not run the fsmonitor hook here, so the test cannot detect it");
    }
}
