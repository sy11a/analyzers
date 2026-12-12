using System.Globalization;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The object-level git reads (case 0011 R-005, R-062) against real repositories: a revision resolved to a commit id, a commit's
/// tree listed with modes, types and sizes, and one blob read as text by its id - every answer bounded and failing closed as
/// <see cref="GitReadException"/>. The attack tests build a partial clone whose repository config allows a protocol and names a
/// promisor remote that would run a program or fetch: a read of a missing object must not fetch and must fail closed. Replace
/// refs are ignored. The tests change the PATH and environment variables of the test process, and put them back.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitObjectsRealGitTests : IDisposable
{
    private const string Absent = "0123456789abcdef0123456789abcdef01234567";

    private readonly ProcessStateScope _state = new("GIT_DIR", "GIT_WORK_TREE");

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-gitobjects-").FullName);

    public GitObjectsRealGitTests()
    {
        // Outside every fixture: the resolver skips PATH entries below the current directory.
        string outside = Path.Combine(_base, "outside");
        _ = Directory.CreateDirectory(outside);
        Directory.SetCurrentDirectory(outside);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    private async Task<string> RepositoryWithAsync(string name, params (string Path, string Text)[] files)
    {
        string repository = await RealGit.InitAsync(_base, name, Token);
        foreach ((string path, string text) in files)
        {
            RealGit.Write(repository, path, text);
        }

        _ = await RealGit.CommitAllAsync(repository, Token);
        return repository;
    }

    // ---- ResolveCommitAsync

    [Fact]
    public async Task ResolveCommit_Head_IsTheFullObjectIdOfTheCommitAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"));

        string oid = await GitObjects.ResolveCommitAsync(repository, "HEAD", Token);

        Assert.Equal(await RealGit.ParseAsync(repository, "HEAD", Token), oid);
        Assert.Equal(40, oid.Length);
    }

    [Fact]
    public async Task ResolveCommit_AnAnnotatedTag_PeelsToItsCommitAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"));
        _ = await RealGit.RunAsync(repository, Token, "tag", "-a", "v1", "-m", "release");

        string oid = await GitObjects.ResolveCommitAsync(repository, "v1", Token);

        Assert.Equal(await RealGit.ParseAsync(repository, "HEAD", Token), oid);
        Assert.NotEqual(await RealGit.ParseAsync(repository, "v1", Token), oid, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ResolveCommit_ABranchAndAnAncestorSpelling_ResolveAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "one\n"));
        string first = await RealGit.ParseAsync(repository, "HEAD", Token);
        RealGit.Write(repository, "a.txt", "two\n");
        _ = await RealGit.CommitAllAsync(repository, Token);
        _ = await RealGit.RunAsync(repository, Token, "branch", "topic", first);

        Assert.Equal(first, await GitObjects.ResolveCommitAsync(repository, "topic", Token));
        Assert.Equal(first, await GitObjects.ResolveCommitAsync(repository, "HEAD~1", Token));
    }

    [Fact]
    public async Task ResolveCommit_ARevisionThatNamesNoCommit_FailsWithGitsWordsAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"));

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ResolveCommitAsync(repository, "nope", Token));

        Assert.StartsWith("git rev-parse --verify --end-of-options nope^{commit} failed (exit 128): ", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveCommit_ABlobSpelling_IsNotACommitAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"));

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ResolveCommitAsync(repository, "HEAD:a.txt", Token));

        Assert.StartsWith("git rev-parse --verify --end-of-options HEAD:a.txt^{commit} failed (exit 128)", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-x")]
    [InlineData("--upload-pack=x")]
    [InlineData("HEAD\0")]
    [InlineData("HEAD\n")]
    [InlineData("HEAD\u001b[2J")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ResolveCommit_ARevisionThatCannotBeOne_IsRefusedBeforeGitRunsAsync(string revision)
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"));

        _ = await Assert.ThrowsAnyAsync<ArgumentException>(
            async () => await GitObjects.ResolveCommitAsync(repository, revision, Token));
    }

    [Fact]
    public async Task ResolveCommit_ACancelledTokenFailsClosedWithoutStartingGitAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"));

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await GitObjects.ResolveCommitAsync(repository, "HEAD", new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task ResolveCommit_AGitDirInTheCallersEnvironment_DoesNotMoveTheReadAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"));
        string other = await RepositoryWithAsync("other", ("b.txt", "other\n"));
        Environment.SetEnvironmentVariable("GIT_DIR", Path.Combine(other, ".git"));
        Environment.SetEnvironmentVariable("GIT_WORK_TREE", other);

        string oid = await GitObjects.ResolveCommitAsync(repository, "HEAD", Token);

        Assert.Equal(await RealGit.ParseAsync(repository, "HEAD", Token), oid);
        Assert.NotEqual(await RealGit.ParseAsync(other, "HEAD", Token), oid, StringComparer.Ordinal);
    }

    // ---- ListTreeAsync

    [Fact]
    public async Task ListTree_GivesEveryEntryWithItsModeTypeSizeAndRawPathAsync()
    {
        string repository = await RepositoryWithAsync(
            "repo",
            ("a.txt", "hello\n"),
            ("dir/with space.txt", "x"),
            ("new\nline.txt", "yy"),
            ("ünï.txt", "zzz"),
            ("run.sh", "#!/bin/sh\n"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path.Combine(repository, "run.sh"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        _ = File.CreateSymbolicLink(Path.Combine(repository, "link"), "a.txt");
        _ = await RealGit.RunAsync(repository, Token, "add", "-A");
        _ = await RealGit.RunAsync(repository, Token, "update-index", "--add", "--cacheinfo", "160000," + Absent + ",sub");
        _ = await RealGit.RunAsync(repository, Token, "commit", "--quiet", "-m", "more");
        string commit = await GitObjects.ResolveCommitAsync(repository, "HEAD", Token);

        IReadOnlyList<GitTreeEntry> entries = await GitObjects.ListTreeAsync(repository, commit, 1_000_000, Token);

        Dictionary<string, GitTreeEntry> byPath = entries.ToDictionary(e => e.Path, StringComparer.Ordinal);
        Assert.Equal(7, entries.Count);
        AssertEntry(byPath["a.txt"], "100644", GitTreeEntryType.Blob, 6);
        AssertEntry(byPath["dir/with space.txt"], "100644", GitTreeEntryType.Blob, 1);
        AssertEntry(byPath["new\nline.txt"], "100644", GitTreeEntryType.Blob, 2);
        AssertEntry(byPath["ünï.txt"], "100644", GitTreeEntryType.Blob, 3);
        AssertEntry(byPath["run.sh"], "100755", GitTreeEntryType.Blob, 10);
        AssertEntry(byPath["link"], "120000", GitTreeEntryType.Blob, 5);
        AssertEntry(byPath["sub"], "160000", GitTreeEntryType.Commit, size: null);
        Assert.Equal(Absent, byPath["sub"].Oid);
        Assert.All(entries, e => Assert.Equal(40, e.Oid.Length));
    }

    private static void AssertEntry(GitTreeEntry entry, string mode, GitTreeEntryType type, long? size)
    {
        Assert.Equal(mode, entry.Mode);
        Assert.Equal(type, entry.Type);
        Assert.Equal(size, entry.Size);
    }

    [Fact]
    public async Task ListTree_IsTheCommitAndNotTheWorkTreeAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"), ("b.txt", "bye\n"));
        string commit = await GitObjects.ResolveCommitAsync(repository, "HEAD", Token);
        RealGit.Write(repository, "a.txt", "edited and longer\n");
        File.Delete(Path.Combine(repository, "b.txt"));
        RealGit.Write(repository, "c.txt", "new");

        IReadOnlyList<GitTreeEntry> entries = await GitObjects.ListTreeAsync(repository, commit, 1_000_000, Token);

        Assert.Equal([("a.txt", 6L), ("b.txt", 4L)], entries.Select(e => (e.Path, e.Size!.Value)));
    }

    [Fact]
    public async Task ListTree_AnEmptyCommitIsAnEmptyListAsync()
    {
        string repository = await RepositoryWithAsync("repo");
        string commit = await GitObjects.ResolveCommitAsync(repository, "HEAD", Token);

        Assert.Empty(await GitObjects.ListTreeAsync(repository, commit, 1_000_000, Token));
    }

    [Fact]
    public async Task ListTree_FromASubdirectory_StillListsTheWholeTreeWithRepositoryRelativePathsAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("top.txt", "t"), ("sub/inner.txt", "i"));
        string commit = await GitObjects.ResolveCommitAsync(repository, "HEAD", Token);

        IReadOnlyList<GitTreeEntry> entries = await GitObjects.ListTreeAsync(Path.Combine(repository, "sub"), commit, 1_000_000, Token);

        Assert.Equal(["sub/inner.txt", "top.txt"], entries.Select(e => e.Path).Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public async Task ListTree_OutputPastTheCapFailsWithTheSpecificMessageAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"), ("b.txt", "bye\n"));
        string commit = await GitObjects.ResolveCommitAsync(repository, "HEAD", Token);

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ListTreeAsync(repository, commit, 10, Token));

        Assert.Equal($"git ls-tree -r -l -z --full-tree {commit}: output larger than 10 bytes", ex.Message);
    }

    [Fact]
    public async Task ListTree_AListingExactlyAtTheCapPassesAndOneByteLessFailsAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"), ("b.txt", "bye\n"));
        string commit = await GitObjects.ResolveCommitAsync(repository, "HEAD", Token);
        string listing = await RealGit.RunAsync(repository, Token, "ls-tree", "-r", "-l", "-z", "--full-tree", commit);

        IReadOnlyList<GitTreeEntry> entries = await GitObjects.ListTreeAsync(repository, commit, listing.Length, Token);
        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ListTreeAsync(repository, commit, listing.Length - 1, Token));

        Assert.Equal(2, entries.Count);
        Assert.Contains(
            "output larger than " + (listing.Length - 1).ToString(CultureInfo.InvariantCulture) + " bytes",
            ex.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ListTree_ArgumentsThatAreNotWhatTheReadExpects_AreRefusedAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"));

        _ = await Assert.ThrowsAsync<ArgumentException>(async () => await GitObjects.ListTreeAsync(repository, "HEAD", 100, Token));
        _ = await Assert.ThrowsAsync<ArgumentException>(async () => await GitObjects.ListTreeAsync(repository, "--output=x", 100, Token));
        _ = await Assert.ThrowsAsync<ArgumentException>(async () => await GitObjects.ListTreeAsync(repository, Absent.ToUpperInvariant(), 100, Token));
        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await GitObjects.ListTreeAsync(repository, Absent, 0, Token));
        _ = await Assert.ThrowsAnyAsync<ArgumentException>(async () => await GitObjects.ListTreeAsync(repository, " ", 100, Token));
    }

    [Fact]
    public async Task ListTree_AnObjectThatIsNotInTheRepository_FailsWithGitsWordsAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"));

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ListTreeAsync(repository, Absent, 1000, Token));

        Assert.StartsWith($"git ls-tree -r -l -z --full-tree {Absent} failed (exit 128): ", ex.Message, StringComparison.Ordinal);
    }

    // ---- ReadBlobTextAsync

    private static GitTreeEntry BlobEntry(string oid, long? size, string path = "a.txt", string mode = "100644", GitTreeEntryType type = GitTreeEntryType.Blob)
        => new(mode, type, oid, size, path);

    private static async Task<GitTreeEntry> EntryOfAsync(string repository, string path)
    {
        string commit = await GitObjects.ResolveCommitAsync(repository, "HEAD", Token);
        IReadOnlyList<GitTreeEntry> entries = await GitObjects.ListTreeAsync(repository, commit, 1_000_000, Token);
        return entries.Single(e => string.Equals(e.Path, path, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReadBlobText_IsTheBlobsContentUnchangedAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "line one\r\nline two\n"), ("empty.txt", string.Empty));

        Assert.Equal("line one\r\nline two\n", await GitObjects.ReadBlobTextAsync(repository, await EntryOfAsync(repository, "a.txt"), 100, Token));
        Assert.Equal(string.Empty, await GitObjects.ReadBlobTextAsync(repository, await EntryOfAsync(repository, "empty.txt"), 100, Token));
    }

    [Fact]
    public async Task ReadBlobText_OneLeadingByteOrderMarkIsDroppedAfterTheDecodeAsync()
    {
        string repository = await RealGit.InitAsync(_base, "repo", Token);
        RealGit.WriteBytes(repository, "one.txt", [0xEF, 0xBB, 0xBF, .. "x"u8]);
        RealGit.WriteBytes(repository, "two.txt", [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, .. "x"u8]);
        _ = await RealGit.CommitAllAsync(repository, Token);

        Assert.Equal("x", await GitObjects.ReadBlobTextAsync(repository, await EntryOfAsync(repository, "one.txt"), 100, Token));
        Assert.Equal("\uFEFFx", await GitObjects.ReadBlobTextAsync(repository, await EntryOfAsync(repository, "two.txt"), 100, Token));
    }

    [Fact]
    public async Task ReadBlobText_ABlobThatIsNotUtf8_FailsWithTheDecodeMessageAsync()
    {
        string repository = await RealGit.InitAsync(_base, "repo", Token);
        RealGit.WriteBytes(repository, "bad.txt", [0xFF, 0xFE, 0x41, 0x00]);
        _ = await RealGit.CommitAllAsync(repository, Token);
        GitTreeEntry entry = await EntryOfAsync(repository, "bad.txt");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ReadBlobTextAsync(repository, entry, 100, Token));

        Assert.Equal(
            $"git cat-file blob {entry.Oid}: output is not valid UTF-8 (UTF-16 or another encoding is not read)",
            ex.Message);
    }

    [Fact]
    public async Task ReadBlobText_AListingThatLiedAboutTheSize_IsStoppedByTheReadsOwnCapAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("big.txt", new string('x', 500)));
        GitTreeEntry real = await EntryOfAsync(repository, "big.txt");
        GitTreeEntry lying = real with { Size = 1 };

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ReadBlobTextAsync(repository, lying, 10, Token));

        Assert.Equal($"git cat-file blob {real.Oid}: output larger than 10 bytes", ex.Message);
    }

    [Fact]
    public async Task ReadBlobText_ABlobExactlyAtTheLimitIsReadAndOneByteOverIsRefusedBeforeGitRunsAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("ten.txt", "0123456789"));
        GitTreeEntry entry = await EntryOfAsync(repository, "ten.txt");

        Assert.Equal("0123456789", await GitObjects.ReadBlobTextAsync(repository, entry, 10, Token));
        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ReadBlobTextAsync(repository, entry, 9, Token));
        Assert.Equal("ten.txt: 10 bytes, over the limit of 9 bytes", ex.Message);
    }

    [Theory]
    [InlineData("120000", GitTreeEntryType.Blob, "x.txt: a symbolic link is not read as file content")]
    [InlineData("160000", GitTreeEntryType.Commit, "x.txt: a symbolic link is not read as file content")]
    [InlineData("040000", GitTreeEntryType.Tree, "x.txt: not a blob")]
    public async Task ReadBlobText_ALinkAGitlinkOrANonBlob_IsRefusedByItsEntryBeforeGitRunsAsync(string mode, GitTreeEntryType type, string message)
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"));

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ReadBlobTextAsync(repository, BlobEntry(Absent, 5, "x.txt", mode, type), 100, Token));

        Assert.Equal(message, ex.Message);
    }

    [Fact]
    public async Task ReadBlobText_AnEntryWithoutASize_IsRefusedAsOverTheLimitAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"));

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ReadBlobTextAsync(repository, BlobEntry(Absent, size: null), 100, Token));

        Assert.Equal("a.txt: size unknown, over the limit of 100 bytes", ex.Message);
    }

    [Fact]
    public async Task ReadBlobText_APathInAMessageIsSanitisedAndCappedAt300CharactersAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"));
        string hostile = "a\nb\u001b[2Jc\u202ed\u2028e" + new string('z', 400);

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ReadBlobTextAsync(repository, BlobEntry(Absent, 5, hostile, "120000"), 100, Token));

        string expectedPath = ("a?b?[2Jc?d?e" + new string('z', 400))[..300];
        Assert.Equal(expectedPath + ": a symbolic link is not read as file content", ex.Message);
    }

    [Fact]
    public async Task ReadBlobText_ABlobTheRepositoryLacks_FailsWithGitsWordsAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"));

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ReadBlobTextAsync(repository, BlobEntry(Absent, 5), 100, Token));

        Assert.StartsWith($"git cat-file blob {Absent} failed (exit 128): ", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadBlobText_ArgumentsThatAreNotWhatTheReadExpects_AreRefusedAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "hello\n"));

        _ = await Assert.ThrowsAsync<ArgumentException>(
            async () => await GitObjects.ReadBlobTextAsync(repository, BlobEntry("--batch", 5), 100, Token));
        _ = await Assert.ThrowsAsync<ArgumentException>(
            async () => await GitObjects.ReadBlobTextAsync(repository, BlobEntry("HEAD", 5), 100, Token));
        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            async () => await GitObjects.ReadBlobTextAsync(repository, BlobEntry(Absent, 5), 0, Token));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(
            async () => await GitObjects.ReadBlobTextAsync(repository, null!, 100, Token));
    }

    // ---- replace refs are ignored

    [Fact]
    public async Task ReplaceRefs_DoNotSwapTheTreeOfAListedCommitAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("a.txt", "one\n"));
        string first = await RealGit.ParseAsync(repository, "HEAD", Token);
        RealGit.Write(repository, "b.txt", "two\n");
        string second = await RealGit.CommitAllAsync(repository, Token);
        _ = await RealGit.RunAsync(repository, Token, "replace", first, second);
        string plain = await RealGit.RunAsync(repository, Token, "ls-tree", "-r", "--name-only", first);
        Assert.Contains("b.txt", plain, StringComparison.Ordinal);

        IReadOnlyList<GitTreeEntry> entries = await GitObjects.ListTreeAsync(repository, first, 1_000_000, Token);

        Assert.Equal(["a.txt"], entries.Select(e => e.Path), StringComparer.Ordinal);
    }

    [Fact]
    public async Task ReplaceRefs_DoNotSwapTheContentOfABlobAsync()
    {
        string repository = await RepositoryWithAsync("repo", ("x.txt", "one\n"));
        GitTreeEntry original = await EntryOfAsync(repository, "x.txt");
        RealGit.Write(repository, "x.txt", "two\n");
        _ = await RealGit.CommitAllAsync(repository, Token);
        string replacement = (await RealGit.RunAsync(repository, Token, "rev-parse", "HEAD:x.txt")).Trim();
        _ = await RealGit.RunAsync(repository, Token, "replace", original.Oid, replacement);
        Assert.Equal("two\n", await RealGit.RunAsync(repository, Token, "cat-file", "blob", original.Oid));

        string text = await GitObjects.ReadBlobTextAsync(repository, original, 100, Token);

        Assert.Equal("one\n", text);
    }

    // ---- a partial clone whose config would let a read fetch (the attack)

    private sealed record PartialClone(string Origin, string Checkout, string Marker, string MissingBlob);

    // An origin that serves partial clones, a clone with no blobs, and a promisor remote that is the program `helper.sh`
    // (the `ext::` transport) with `protocol.ext.allow=always` in the clone's own config - the config that beat a forced
    // `protocol.allow=never`. The helper touches the marker: a marker is a fetch that was attempted.
    private async Task<PartialClone> PartialCloneAsync()
    {
        string origin = await RepositoryWithAsync("origin", ("a.txt", "hello\n"), ("dir/b.txt", "bigger\n"));
        _ = await RealGit.RunAsync(origin, Token, "config", "uploadpack.allowFilter", "true");
        _ = await RealGit.RunAsync(origin, Token, "config", "uploadpack.allowAnySHA1InWant", "true");
        string clone = Path.Combine(_base, "clone");
        _ = await RealGit.RunAsync(_base, Token, "clone", "--quiet", "--filter=blob:none", "--no-checkout", "file://" + origin, clone);

        string marker = Path.Combine(_base, "fetch-attempted");
        string helper = await PlantedGit.PlantAsync(Path.Combine(_base, "helper-bin"), PlantedGit.MarkerScript(marker), Token);
        string helperProgram = Path.Combine(Path.GetDirectoryName(helper)!, "helper.sh");
        File.Move(helper, helperProgram);
        _ = await RealGit.RunAsync(clone, Token, "config", "protocol.ext.allow", "always");
        _ = await RealGit.RunAsync(clone, Token, "config", "protocol.file.allow", "always");
        _ = await RealGit.RunAsync(clone, Token, "remote", "set-url", "origin", "ext::" + helperProgram);
        string missing = (await RealGit.RunAsync(origin, Token, "rev-parse", "HEAD:a.txt")).Trim();
        return new PartialClone(origin, clone, marker, missing);
    }

    [Fact]
    public async Task APartialCloneWithAnOpenProtocolConfig_PlainGitFetchesFromThePromisorRemote_TheControlAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "the promisor helper is a shell script");
        PartialClone setup = await PartialCloneAsync();

        (int exitCode, _, _) = await RealGit.TryRunAsync(setup.Checkout, environment: null, Token, "cat-file", "blob", setup.MissingBlob);

        Assert.NotEqual(0, exitCode);
        Assert.True(File.Exists(setup.Marker), "the setup does not make a plain git reach the promisor remote: the attack tests below prove nothing");
    }

    [Fact]
    public async Task ReadBlobText_OfAMissingObjectInAPartialClone_DoesNotFetchAndFailsClosedAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "the promisor helper is a shell script");
        PartialClone setup = await PartialCloneAsync();

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ReadBlobTextAsync(setup.Checkout, BlobEntry(setup.MissingBlob, 6), 100, Token));

        Assert.StartsWith($"git cat-file blob {setup.MissingBlob} failed (exit ", ex.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(setup.Marker), "the read ran the promisor remote's program");
    }

    [Fact]
    public async Task ListTree_OfAPartialClone_DoesNotFetchTheSizesAndFailsClosedAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "the promisor helper is a shell script");
        PartialClone setup = await PartialCloneAsync();
        string commit = await GitObjects.ResolveCommitAsync(setup.Checkout, "HEAD", Token);

        _ = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ListTreeAsync(setup.Checkout, commit, 1_000_000, Token));

        Assert.False(File.Exists(setup.Marker), "the listing ran the promisor remote's program");
    }

    [Fact]
    public async Task ReadBlobText_OfAMissingObjectWhereTheFileProtocolIsOpen_DoesNotFetchTheObjectAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "the file transport is exercised with the Unix tools");
        string origin = await RepositoryWithAsync("origin", ("a.txt", "hello\n"));
        _ = await RealGit.RunAsync(origin, Token, "config", "uploadpack.allowFilter", "true");
        _ = await RealGit.RunAsync(origin, Token, "config", "uploadpack.allowAnySHA1InWant", "true");
        string clone = Path.Combine(_base, "clone");
        _ = await RealGit.RunAsync(_base, Token, "clone", "--quiet", "--filter=blob:none", "--no-checkout", "file://" + origin, clone);
        _ = await RealGit.RunAsync(clone, Token, "config", "protocol.file.allow", "always");
        _ = await RealGit.RunAsync(clone, Token, "config", "protocol.allow", "always");
        string blob = (await RealGit.RunAsync(origin, Token, "rev-parse", "HEAD:a.txt")).Trim();

        _ = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ReadBlobTextAsync(clone, BlobEntry(blob, 6), 100, Token));

        Dictionary<string, string> noLazyFetch = new(StringComparer.Ordinal) { ["GIT_NO_LAZY_FETCH"] = "1" };
        (int exitCode, _, _) = await RealGit.TryRunAsync(clone, noLazyFetch, Token, "cat-file", "-e", blob);
        Assert.NotEqual(0, exitCode);
    }

    [Fact]
    public async Task Reads_OfAPartialCloneWhoseCommitAndTreesArePresent_StillResolveAndListTheRefsAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "the promisor helper is a shell script");
        PartialClone setup = await PartialCloneAsync();

        string commit = await GitObjects.ResolveCommitAsync(setup.Checkout, "HEAD", Token);

        Assert.Equal(await RealGit.ParseAsync(setup.Origin, "HEAD", Token), commit);
        Assert.False(File.Exists(setup.Marker));
    }
}
