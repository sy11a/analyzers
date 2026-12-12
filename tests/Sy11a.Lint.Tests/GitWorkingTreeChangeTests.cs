using System.Globalization;
using System.Security.Cryptography;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Workspace;

namespace Sy11a.Lint.Tests;

// The GIT_GLOB_PATHSPECS test changes the process environment, which every git child started
// meanwhile inherits; a collection that disables parallelization keeps it away from other tests.
[Collection(GitWorkingTreeChangeTests.SerialName)]
public sealed class GitWorkingTreeChangeTests : IAsyncLifetime
{
    public const string SerialName = "GitWorkingTreeChange";

    [CollectionDefinition(SerialName, DisableParallelization = true)]
    public sealed class Serial;

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-wtc-").FullName;
    private readonly string _temp = Directory.CreateTempSubdirectory("sy11a-wtc-temp-").FullName;
    private readonly string _extra = Directory.CreateTempSubdirectory("sy11a-wtc-extra-").FullName;
    private string _forkSha = string.Empty;

    public async ValueTask InitializeAsync()
    {
        await Git.InitAsync(_root);
        Write("mod.cs", "one\ntwo\nthree\nfour\nfive\n");
        Write("long.cs", LongContent());
        Write("committed.cs", "1\n2\n3\n4\n5\n6\n");
        Write("staged.cs", "1\n2\n3\n4\n5\n6\n");
        Write("unstaged.cs", "1\n2\n3\n4\n5\n6\n");
        _ = await Git.RunAsync(_root, "add", "-A");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "initial");
        _forkSha = await Git.RunAsync(_root, "rev-parse", "HEAD");
        _ = await Git.RunAsync(_root, "checkout", "-q", "-b", "work");
    }

    public ValueTask DisposeAsync()
    {
        foreach (string directory in new[] { _root, _temp, _extra })
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(directory, recursive: true);
        }

        return ValueTask.CompletedTask;
    }

    private static string LongContent(string line5 = "line 5 of the original file")
    {
        string[] lines = [.. Enumerable.Range(1, 20).Select(static i => "line " + i.ToString(CultureInfo.InvariantCulture) + " of the original file")];
        lines[4] = line5;
        return string.Join('\n', lines) + "\n";
    }

    private static void WriteIn(string root, string relativePath, string content)
    {
        string full = Path.Combine(root, relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private void Write(string relativePath, string content) => WriteIn(_root, relativePath, content);

    private static bool CSharpOnly(string path) => path.EndsWith(".cs", StringComparison.Ordinal);

    private static void AssertRanges(ChangedLines lines, string path, params (int Start, int End)[] expected)
    {
        ChangedFileLines file = lines.Files[path];
        Assert.False(file.WholeFile);
        Assert.Equal(expected, file.Ranges.Select(static r => (r.StartLine, r.EndLine)));
    }

    private static async Task<string> IndexHashAsync(string root)
    {
        string indexPath = await Git.RunAsync(root, "rev-parse", "--git-path", "index");
        return Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(
            Path.Combine(root, indexPath), TestContext.Current.CancellationToken)));
    }

    private static void AssertDirectoryEmpty(string directory)
        => Assert.Empty(Directory.EnumerateFileSystemEntries(directory));

    private static string[] SharedIndexNames(string gitDir)
        => [.. Directory.EnumerateFiles(gitDir, "sharedindex.*").Select(static p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];

    // Every entry under .git by relative path: size and content hash for a file, null for a directory.
    // No mtimes: git rewrites them harmlessly on a refresh; a changed name, size or content is a write.
    private static Dictionary<string, string?> SnapshotGitDirectory(string root)
    {
        string gitDir = Path.Combine(root, ".git");
        Dictionary<string, string?> entries = [with(StringComparer.Ordinal)];
        foreach (string path in Directory.EnumerateFileSystemEntries(gitDir, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(gitDir, path).Replace('\\', '/');
            entries[relative] = Directory.Exists(path)
                ? null
                : string.Create(CultureInfo.InvariantCulture, $"{new FileInfo(path).Length}:{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}");
        }

        return entries;
    }

    private async Task<(WorkingTreeChange Change, List<string> Offered)> ChangeRecordingOfferedAsync(Func<string, bool> accept)
    {
        List<string> offered = [];
        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(
            _root,
            "master",
            path =>
            {
                offered.Add(path);
                return accept(path);
            },
            _temp,
            TestContext.Current.CancellationToken);
        return (change, offered);
    }

    [Fact]
    public async Task UnstagedMoveWithAnEdit_IsOneEntryUnderTheNewPathWithOnlyTheEditedLineAsync()
    {
        File.Move(Path.Combine(_root, "long.cs"), Path.Combine(_root, "moved.cs"));
        Write("moved.cs", LongContent("line 5 EDITED"));

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal("moved.cs", Assert.Single(change.Lines.Files).Key);
        AssertRanges(change.Lines, "moved.cs", (5, 5));
        Assert.False(change.Lines.IsChanged("long.cs"));
    }

    [Fact]
    public async Task PureUnstagedMove_IsOneEntryUnderTheNewPathWithNoRangesAsync()
    {
        File.Move(Path.Combine(_root, "mod.cs"), Path.Combine(_root, "renamed.cs"));

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal("renamed.cs", Assert.Single(change.Lines.Files).Key);
        AssertRanges(change.Lines, "renamed.cs");
        Assert.False(change.Lines.IsChanged("mod.cs"));
    }

    [Fact]
    public async Task AcceptedUntrackedFile_IsWholeFileAsync()
    {
        Write("fresh.cs", "a\nb\n");

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal("fresh.cs", Assert.Single(change.Lines.Files).Key);
        Assert.True(change.Lines.Files["fresh.cs"].WholeFile);
    }

    [Fact]
    public async Task WorkspaceChange_ARootProjectMakesEveryUntrackedCSharpFileCountAsync()
    {
        Write("App.csproj", "<Project />\n");
        Write("deep/er/fresh.cs", "a\n");
        Write("notes.txt", "a\n");

        WorkingTreeChange change = await WorkspaceChange.ComputeAsync(_root, "master", _temp, TestContext.Current.CancellationToken);

        Assert.Equal(["App.csproj", "deep/er/fresh.cs"], [.. change.Lines.Files.Keys.Order(StringComparer.Ordinal)]);
    }

    [Fact]
    public async Task WorkspaceChange_OnlyUntrackedCSharpFilesUnderAProjectDirectoryCountAsync()
    {
        Write("App/App.csproj", "<Project />\n");
        Write("App/sub/inside.cs", "a\n");
        Write("App/readme.txt", "a\n");
        Write("Other/outside.cs", "a\n");

        WorkingTreeChange change = await WorkspaceChange.ComputeAsync(_root, "master", _temp, TestContext.Current.CancellationToken);

        Assert.Equal(["App/App.csproj", "App/sub/inside.cs"], [.. change.Lines.Files.Keys.Order(StringComparer.Ordinal)]);
    }

    [Theory]
    [InlineData("Directory.Build.props")]
    [InlineData("Directory.Build.targets")]
    [InlineData("Directory.Packages.props")]
    [InlineData("Directory.Build.rsp")]
    [InlineData(".editorconfig")]
    [InlineData("rules.globalconfig")]
    [InlineData("directory.build.props")]
    public async Task WorkspaceChange_AnUntrackedBuildInputInAProjectDirectoryOrAnAncestorCountsAsync(string name)
    {
        Write("src/App/App.csproj", "<Project />\n");
        Write("src/App/" + name, "a\n");
        Write("src/" + name, "a\n");
        Write(name, "a\n");

        WorkingTreeChange change = await WorkspaceChange.ComputeAsync(_root, "master", _temp, TestContext.Current.CancellationToken);

        foreach (string path in new[] { "src/App/" + name, "src/" + name, name })
        {
            Assert.True(change.Lines.Files.TryGetValue(path, out ChangedFileLines? file), path);
            Assert.True(file.WholeFile, path);
        }
    }

    [Fact]
    public async Task WorkspaceChange_AnUntrackedCsprojCountsAsWholeFileAsync()
    {
        Write("New/New.csproj", "<Project />\n");

        WorkingTreeChange change = await WorkspaceChange.ComputeAsync(_root, "master", _temp, TestContext.Current.CancellationToken);

        Assert.True(change.Lines.Files["New/New.csproj"].WholeFile);
    }

    [Fact]
    public async Task WorkspaceChange_UntrackedFilesTheBuildDoesNotReadStayOutAsync()
    {
        Write("src/App/App.csproj", "<Project />\n");
        Write("notes.md", "a\n");
        Write("src/App/data.json", "{}\n");
        Write("docs/Directory.Build.props", "<Project />\n");
        Write("docs/rules.globalconfig", "a\n");
        Write("docs/outside.cs", "a\n");

        WorkingTreeChange change = await WorkspaceChange.ComputeAsync(_root, "master", _temp, TestContext.Current.CancellationToken);

        Assert.Equal("src/App/App.csproj", Assert.Single(change.Lines.Files).Key);
    }

    [Fact]
    public async Task RejectedUntrackedFiles_AreAbsentAsync()
    {
        Write("notes.txt", "a\n");
        Write("rejected.cs", "a\n");
        Write("accepted.cs", "a\n");

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => p is not "rejected.cs" && CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal("accepted.cs", Assert.Single(change.Lines.Files).Key);
        Assert.False(change.Lines.Files.ContainsKey("notes.txt"));
        Assert.False(change.Lines.Files.ContainsKey("rejected.cs"));
    }

    [Fact]
    public async Task CommittedStagedAndUnstagedChanges_AreAllPresentWithTheirRangesAsync()
    {
        Write("committed.cs", "1\nCOMMITTED\n3\n4\n5\n6\n");
        _ = await Git.RunAsync(_root, "add", "committed.cs");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "work");
        Write("staged.cs", "1\n2\n3\nSTAGED\n5\n6\n");
        _ = await Git.RunAsync(_root, "add", "staged.cs");
        Write("unstaged.cs", "1\n2\n3\n4\n5\nUNSTAGED\n");

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal(3, change.Lines.Files.Count);
        AssertRanges(change.Lines, "committed.cs", (2, 2));
        AssertRanges(change.Lines, "staged.cs", (4, 4));
        AssertRanges(change.Lines, "unstaged.cs", (6, 6));
    }

    [Fact]
    public async Task BaseSha_IsTheMergeBaseAndACommitOnlyOnTheBaseBranchIsNotInTheChangeAsync()
    {
        Write("committed.cs", "1\nCOMMITTED\n3\n4\n5\n6\n");
        _ = await Git.RunAsync(_root, "add", "committed.cs");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "work");
        _ = await Git.RunAsync(_root, "checkout", "-q", "master");
        Write("only-on-base.cs", "a\n");
        Write("mod.cs", "one\ntwo\nthree\nfour\nBASE\n");
        _ = await Git.RunAsync(_root, "add", "-A");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "base moved on");
        _ = await Git.RunAsync(_root, "checkout", "-q", "work");

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal("master", change.BaseRef);
        Assert.Equal(await Git.RunAsync(_root, "merge-base", "HEAD", "master"), change.BaseSha);
        Assert.Equal(_forkSha, change.BaseSha);
        Assert.Equal("committed.cs", Assert.Single(change.Lines.Files).Key);
        Assert.False(change.Lines.IsChanged("only-on-base.cs"));
        Assert.False(change.Lines.IsChanged("mod.cs"));
    }

    [Fact]
    public async Task TheUsersIndexAndStatus_AreUntouchedByARenameAndUntrackedFilesAsync()
    {
        File.Move(Path.Combine(_root, "long.cs"), Path.Combine(_root, "moved.cs"));
        Write("moved.cs", LongContent("line 5 EDITED"));
        Write("fresh.cs", "a\n");
        Write("notes.txt", "a\n");
        string statusBefore = await Git.RunAsync(_root, "status", "--porcelain");
        string hashBefore = await IndexHashAsync(_root);

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        string hashAfter = await IndexHashAsync(_root);
        string statusAfter = await Git.RunAsync(_root, "status", "--porcelain");
        Assert.True(change.Lines.Files["fresh.cs"].WholeFile);
        AssertRanges(change.Lines, "moved.cs", (5, 5));
        Assert.Equal(hashBefore, hashAfter);
        Assert.Equal(statusBefore, statusAfter);
        Assert.Contains("?? fresh.cs", statusAfter, StringComparison.Ordinal);
        Assert.Contains("?? moved.cs", statusAfter, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("no-such-branch")]
    [InlineData("-no-such-branch")]
    [InlineData("--output=evil")]
    public async Task ABadRef_ThrowsAnAffectedExceptionAsync(string baseRef)
        => _ = await Assert.ThrowsAsync<AffectedException>(async () => await GitChanges.GetWorkingTreeChangeAsync(_root, baseRef, static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken));

    [Fact]
    public async Task TheTempDirectory_IsEmptyAfterASuccessfulCallAsync()
    {
        File.Move(Path.Combine(_root, "mod.cs"), Path.Combine(_root, "renamed.cs"));
        Write("fresh.cs", "a\n");

        _ = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        AssertDirectoryEmpty(_temp);
    }

    [Fact]
    public async Task TheTempDirectory_IsEmptyAfterABadRefAsync()
    {
        _ = await Assert.ThrowsAsync<AffectedException>(async () => await GitChanges.GetWorkingTreeChangeAsync(_root, "no-such-branch", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken));

        AssertDirectoryEmpty(_temp);
    }

    [Fact]
    public async Task TheTempDirectory_IsEmptyAfterAFailureFollowingTheIndexCopyAsync()
    {
        Write("fresh.cs", "a\n");

        _ = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static _ => throw new InvalidOperationException("predicate failed"), _temp, TestContext.Current.CancellationToken));

        AssertDirectoryEmpty(_temp);
    }

    [Fact]
    public async Task UntrackedFilesWithGlobCharactersInTheirNames_AreMatchedLiterallyAsync()
    {
        Write("a*.cs", "a\n");
        Write("[ab].cs", "a\n");
        Write("a-x.cs", "a\n");

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => p is not "a-x.cs" && CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal(["[ab].cs", "a*.cs"], change.Lines.Files.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.All(change.Lines.Files.Values, static f => Assert.True(f.WholeFile));
        Assert.False(change.Lines.Files.ContainsKey("a-x.cs"));
        Assert.False(change.Lines.Files.ContainsKey("a.cs"));
        Assert.False(change.Lines.Files.ContainsKey("b.cs"));
    }

    [Fact]
    public async Task AGlobNamedUntrackedFileThatMatchesNothingElse_DoesNotThrowAsync()
    {
        Write("[ab].cs", "a\n");

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal("[ab].cs", Assert.Single(change.Lines.Files).Key);
    }

    [Fact]
    public async Task WithASplitIndex_NoSharedIndexIsCreatedAndTheUsersIndexIsUntouchedAsync()
    {
        _ = await Git.RunAsync(_root, "config", "core.splitIndex", "true");
        Write("extra.cs", "x\n");
        _ = await Git.RunAsync(_root, "add", "extra.cs");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "after split index config");
        _ = await Git.RunAsync(_root, "update-index", "--split-index");
        for (int i = 0; i < 30; i++)
        {
            Write(string.Create(CultureInfo.InvariantCulture, $"fresh{i}.cs"), "a\n");
        }

        File.Move(Path.Combine(_root, "mod.cs"), Path.Combine(_root, "renamed.cs"));
        string gitDir = Path.Combine(_root, ".git");
        string[] sharedBefore = SharedIndexNames(gitDir);
        string hashBefore = await IndexHashAsync(_root);

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.NotEmpty(sharedBefore);
        Assert.Equal(sharedBefore, SharedIndexNames(gitDir), StringComparer.Ordinal);
        Assert.Equal(hashBefore, await IndexHashAsync(_root));
        Assert.Equal(32, change.Lines.Files.Count);
        AssertRanges(change.Lines, "renamed.cs");
        // 30 untracked freshN.cs files plus extra.cs, which is committed but new against the base.
        Assert.Equal(31, change.Lines.Files.Count(static f => f.Value.WholeFile));
        Assert.True(change.Lines.Files["extra.cs"].WholeFile);
        Assert.False(change.Lines.IsChanged("mod.cs"));
    }

    [Fact]
    public async Task WithoutAnIndexFile_TheEditIsReportedAndNoIndexFileIsCreatedAsync()
    {
        string indexPath = Path.Combine(_root, ".git", "index");
        File.Delete(indexPath);
        Write("mod.cs", "one\ntwo\nthree\nfour\nFIVE\n");

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal("mod.cs", Assert.Single(change.Lines.Files).Key);
        AssertRanges(change.Lines, "mod.cs", (5, 5));
        Assert.False(File.Exists(indexPath));
    }

    [Fact]
    public async Task ManyAcceptedUntrackedFiles_AreAllReportedOnceAcrossChunksAsync()
    {
        string[] names = [.. Enumerable.Range(0, 101).Select(static i => string.Create(CultureInfo.InvariantCulture, $"many{i:D3}.cs"))];
        foreach (string name in names)
        {
            Write(name, "a\n");
        }

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal(101, change.Lines.Files.Count);
        Assert.Equal(names, change.Lines.Files.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.All(change.Lines.Files.Values, static f => Assert.True(f.WholeFile));
    }

    [Fact]
    public async Task InALinkedWorktree_AMoveWithAnEditIsOneLineAndTheWorktreesIndexIsUntouchedAsync()
    {
        string worktree = Path.Combine(_extra, "wt");
        _ = await Git.RunAsync(_root, "worktree", "add", "-q", "-b", "wt-branch", worktree, "master");
        File.Move(Path.Combine(worktree, "long.cs"), Path.Combine(worktree, "moved.cs"));
        WriteIn(worktree, "moved.cs", LongContent("line 5 EDITED"));
        WriteIn(worktree, "fresh.cs", "a\n");
        string statusBefore = await Git.RunAsync(worktree, "status", "--porcelain");
        string hashBefore = await IndexHashAsync(worktree);
        string mainHashBefore = await IndexHashAsync(_root);

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(worktree, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal(2, change.Lines.Files.Count);
        AssertRanges(change.Lines, "moved.cs", (5, 5));
        Assert.True(change.Lines.Files["fresh.cs"].WholeFile);
        Assert.False(change.Lines.IsChanged("long.cs"));
        Assert.Equal(hashBefore, await IndexHashAsync(worktree));
        Assert.Equal(mainHashBefore, await IndexHashAsync(_root));
        Assert.Equal(statusBefore, await Git.RunAsync(worktree, "status", "--porcelain"));
        AssertDirectoryEmpty(_temp);
    }

    [Fact]
    public async Task NoRepositoryHookRuns_DuringARenameAndUntrackedFilesCallAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the hook is a shell script");
        string marker = Path.Combine(_extra, "hook-ran");
        string hook = Path.Combine(_root, ".git", "hooks", "post-index-change");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        await File.WriteAllTextAsync(hook, $"#!/bin/sh\necho ran >> '{marker}'\n", TestContext.Current.CancellationToken);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        // Sanity: the hook does fire when git writes the user's index.
        Write("probe.txt", "a\n");
        _ = await Git.RunAsync(_root, "add", "probe.txt");
        Assert.True(File.Exists(marker), "the hook did not fire for a plain git add");
        File.Delete(marker);
        _ = await Git.RunAsync(_root, "rm", "-q", "--cached", "probe.txt");
        File.Delete(marker);
        File.Delete(Path.Combine(_root, "probe.txt"));
        File.Move(Path.Combine(_root, "long.cs"), Path.Combine(_root, "moved.cs"));
        Write("fresh.cs", "a\n");

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        AssertRanges(change.Lines, "moved.cs");
        Assert.True(change.Lines.Files["fresh.cs"].WholeFile);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task TheWholeGitDirectory_IsIdenticalBeforeAndAfterACallAsync()
    {
        File.Move(Path.Combine(_root, "long.cs"), Path.Combine(_root, "moved.cs"));
        Write("moved.cs", LongContent("line 5 EDITED"));
        Write("fresh.cs", "a\n");
        Write("notes.txt", "a\n");
        Dictionary<string, string?> before = SnapshotGitDirectory(_root);

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        AssertRanges(change.Lines, "moved.cs", (5, 5));
        Assert.True(change.Lines.Files["fresh.cs"].WholeFile);
        Assert.Equal(before.OrderBy(static e => e.Key, StringComparer.Ordinal), SnapshotGitDirectory(_root).OrderBy(static e => e.Key, StringComparer.Ordinal));
    }

    [Fact]
    public async Task TheWholeGitDirectory_IsIdenticalWithASplitIndexAsync()
    {
        _ = await Git.RunAsync(_root, "config", "core.splitIndex", "true");
        _ = await Git.RunAsync(_root, "update-index", "--split-index");
        File.Move(Path.Combine(_root, "mod.cs"), Path.Combine(_root, "renamed.cs"));
        Write("fresh.cs", "a\n");
        Dictionary<string, string?> before = SnapshotGitDirectory(_root);

        _ = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal(before.OrderBy(static e => e.Key, StringComparer.Ordinal), SnapshotGitDirectory(_root).OrderBy(static e => e.Key, StringComparer.Ordinal));
    }

    [Fact]
    public async Task AGitignoredUntrackedFile_IsAbsentEvenForAPredicateThatAcceptsEverythingAsync()
    {
        Write(".gitignore", "ignored.cs\n");
        Write("ignored.cs", "a\n");
        Write("kept.cs", "a\n");

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static _ => true, _temp, TestContext.Current.CancellationToken);

        Assert.False(change.Lines.Files.ContainsKey("ignored.cs"));
        Assert.True(change.Lines.Files["kept.cs"].WholeFile);
    }

    [Fact]
    public async Task AnUntrackedFileInANestedDirectory_IsOfferedAndKeyedByItsRelativePathAsync()
    {
        Write("dir/sub/x.cs", "a\n");

        (WorkingTreeChange change, List<string> offered) = await ChangeRecordingOfferedAsync(static p => CSharpOnly(p));

        Assert.Equal(["dir/sub/x.cs"], offered);
        Assert.Equal("dir/sub/x.cs", Assert.Single(change.Lines.Files).Key);
        Assert.True(change.Lines.Files["dir/sub/x.cs"].WholeFile);
    }

    [Fact]
    public async Task AStagedMoveWithAnEdit_IsTheNewPathWithOnlyTheEditedRangeAsync()
    {
        _ = await Git.RunAsync(_root, "mv", "long.cs", "moved.cs");
        Write("moved.cs", LongContent("line 5 EDITED"));

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal("moved.cs", Assert.Single(change.Lines.Files).Key);
        AssertRanges(change.Lines, "moved.cs", (5, 5));
    }

    [Fact]
    public async Task AnUnstagedDelete_IsAPresentKeyWithNoRangesAndNotWholeFileAsync()
    {
        File.Delete(Path.Combine(_root, "mod.cs"));

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal("mod.cs", Assert.Single(change.Lines.Files).Key);
        AssertRanges(change.Lines, "mod.cs");
    }

    [Fact]
    public async Task ATempDirectoryThatDoesNotExist_ThrowsAnAffectedExceptionAsync()
    {
        Write("fresh.cs", "a\n");
        string missing = Path.Combine(_extra, "no-such-directory");

        _ = await Assert.ThrowsAsync<AffectedException>(async () => await GitChanges.GetWorkingTreeChangeAsync(
            _root, "master", static p => CSharpOnly(p), missing, TestContext.Current.CancellationToken));

        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public async Task AnInheritedGlobPathspecsVariable_DoesNotBreakTheCallAsync()
    {
        Write("a*.cs", "a\n");
        Write("a-x.cs", "a\n");
        string? previous = Environment.GetEnvironmentVariable("GIT_GLOB_PATHSPECS");
        Environment.SetEnvironmentVariable(variable: "GIT_GLOB_PATHSPECS", value: "1");
        try
        {
            WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => p is "a*.cs", _temp, TestContext.Current.CancellationToken);

            Assert.Equal("a*.cs", Assert.Single(change.Lines.Files).Key);
            Assert.True(change.Lines.Files["a*.cs"].WholeFile);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable: "GIT_GLOB_PATHSPECS", value: previous);
        }
    }

    [Fact]
    public async Task ABackslashInAnUntrackedFileName_DoesNotThrowTheKeyIsTheSlashFormAndThePredicateSeesSlashesAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a path separator on Windows");
        Write("a\\b.cs", "a\n");

        (WorkingTreeChange change, List<string> offered) = await ChangeRecordingOfferedAsync(static _ => true);

        // The predicate is offered the slash form `a/b.cs`; ChangedLines normalises git's raw `a\b.cs` key to the same form.
        Assert.Equal(["a/b.cs"], offered);
        string key = Assert.Single(change.Lines.Files).Key;
        Assert.Equal("a/b.cs", key);
        Assert.True(change.Lines.Files[key].WholeFile);
        Assert.True(change.Lines.IsWholeFile("a\\b.cs"));
    }

    [Fact]
    public async Task ARepositoryPathWithAColon_StillYieldsAnUnstagedMoveWithAnEditAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a colon is not valid in a Windows path");
        string colonRoot = Path.Combine(_extra, "repo:colon");
        _ = Directory.CreateDirectory(colonRoot);
        await Git.InitAsync(colonRoot);
        WriteIn(colonRoot, "long.cs", LongContent());
        _ = await Git.RunAsync(colonRoot, "add", "-A");
        _ = await Git.RunAsync(colonRoot, "commit", "-q", "-m", "initial");
        _ = await Git.RunAsync(colonRoot, "checkout", "-q", "-b", "work");
        File.Move(Path.Combine(colonRoot, "long.cs"), Path.Combine(colonRoot, "moved.cs"));
        WriteIn(colonRoot, "moved.cs", LongContent("line 5 EDITED"));

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(colonRoot, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal("moved.cs", Assert.Single(change.Lines.Files).Key);
        AssertRanges(change.Lines, "moved.cs", (5, 5));
        AssertDirectoryEmpty(_temp);
    }

    private async Task CommitOnBaseBranchAsync(string message)
    {
        _ = await Git.RunAsync(_root, "checkout", "-q", "master");
        _ = await Git.RunAsync(_root, "add", "-A");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", message);
        _forkSha = await Git.RunAsync(_root, "rev-parse", "HEAD");
        _ = await Git.RunAsync(_root, "checkout", "-q", "work");
        _ = await Git.RunAsync(_root, "merge", "-q", "--ff-only", "master");
    }

    [Fact]
    public async Task PureRename_RenamesMapsTheNewPathToTheOldAndTheBaseTextIsReadableAsync()
    {
        _ = await Git.RunAsync(_root, "mv", "mod.cs", "renamed.cs");

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        KeyValuePair<string, string> rename = Assert.Single(change.Renames);
        Assert.Equal("renamed.cs", rename.Key);
        Assert.Equal("mod.cs", rename.Value);
        Assert.Equal("mod.cs", change.GetBasePath("renamed.cs"));
        string? text = await GitChanges.ReadAtAsync(_root, change.BaseSha, change.GetBasePath("renamed.cs")!, TestContext.Current.CancellationToken);
        Assert.Equal("one\ntwo\nthree\nfour\nfive\n", text);
    }

    [Fact]
    public async Task UnstagedRenameWithAnEdit_RenamesMapsTheNewPathAndOnlyTheEditedLineChangedAsync()
    {
        File.Move(Path.Combine(_root, "long.cs"), Path.Combine(_root, "moved.cs"));
        Write("moved.cs", LongContent("line 5 EDITED"));

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        KeyValuePair<string, string> rename = Assert.Single(change.Renames);
        Assert.Equal("moved.cs", rename.Key);
        Assert.Equal("long.cs", rename.Value);
        Assert.Equal("long.cs", change.GetBasePath("moved.cs"));
        AssertRanges(change.Lines, "moved.cs", (5, 5));
        string? text = await GitChanges.ReadAtAsync(_root, change.BaseSha, "long.cs", TestContext.Current.CancellationToken);
        Assert.Equal(LongContent(), text);
    }

    [Fact]
    public async Task StagedRenameWithAnEdit_RenamesMapsTheNewPathToTheOldAsync()
    {
        _ = await Git.RunAsync(_root, "mv", "long.cs", "moved.cs");
        Write("moved.cs", LongContent("line 5 EDITED"));

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal("long.cs", Assert.Single(change.Renames).Value);
        Assert.Equal("long.cs", change.GetBasePath("moved.cs"));
        AssertRanges(change.Lines, "moved.cs", (5, 5));
    }

    [Fact]
    public async Task ModifiedFile_HasNoRenamesEntryAndItsBasePathIsItselfAsync()
    {
        Write("mod.cs", "one\ntwo\nthree\nfour\nFIVE\n");

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Empty(change.Renames);
        Assert.Equal("mod.cs", change.GetBasePath("mod.cs"));
        AssertRanges(change.Lines, "mod.cs", (5, 5));
    }

    [Fact]
    public async Task CommittedAddedAndUntrackedFiles_HaveNoRenamesEntryAndNoBasePathAsync()
    {
        Write("added.cs", "a\nb\n");
        _ = await Git.RunAsync(_root, "add", "added.cs");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "added");
        Write("fresh.cs", "a\n");

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Empty(change.Renames);
        Assert.Null(change.GetBasePath("added.cs"));
        Assert.Null(change.GetBasePath("fresh.cs"));
    }

    [Fact]
    public async Task DeletedFile_HasNoRenamesEntryAsync()
    {
        File.Delete(Path.Combine(_root, "mod.cs"));

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Empty(change.Renames);
        Assert.Equal("mod.cs", change.GetBasePath("mod.cs"));
    }

    [Fact]
    public async Task FileNotInTheChange_GetBasePathReturnsTheInputUnchangedAsync()
    {
        Write("mod.cs", "one\ntwo\nthree\nfour\nFIVE\n");

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal("committed.cs", change.GetBasePath("committed.cs"));
        Assert.Equal("no/such/file.cs", change.GetBasePath("no/such/file.cs"));
    }

    [Fact]
    public async Task RenameWithASpaceAndANonAsciiName_RenamesHoldsBothDecodedPathsAsync()
    {
        Write("my file.cs", "one\ntwo\nthree\nfour\nfive\n");
        await CommitOnBaseBranchAsync("space name");
        File.Move(Path.Combine(_root, "my file.cs"), Path.Combine(_root, "m\u00ff \u00f1ew \u00e9.cs"));

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        KeyValuePair<string, string> rename = Assert.Single(change.Renames);
        Assert.Equal("m\u00ff \u00f1ew \u00e9.cs", rename.Key);
        Assert.Equal("my file.cs", rename.Value);
        Assert.Equal("my file.cs", change.GetBasePath("m\u00ff \u00f1ew \u00e9.cs"));
        Assert.NotNull(await GitChanges.ReadAtAsync(_root, change.BaseSha, rename.Value, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RenameFromANonAsciiName_RenamesValueIsTheDecodedOldPathAsync()
    {
        Write("\u00e9 old.cs", "one\ntwo\nthree\nfour\nfive\n");
        await CommitOnBaseBranchAsync("non-ascii name");
        File.Move(Path.Combine(_root, "\u00e9 old.cs"), Path.Combine(_root, "plain.cs"));

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Equal("\u00e9 old.cs", change.GetBasePath("plain.cs"));
        Assert.NotNull(await GitChanges.ReadAtAsync(_root, change.BaseSha, "\u00e9 old.cs", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RenameWhoseOldNameHasABackslash_RenamesKeepsTheRawOldNameAndTheBaseTextIsReadableAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a path separator on Windows");
        Write("App\\old.cs", "one\ntwo\nthree\nfour\nfive\n");
        await CommitOnBaseBranchAsync("backslash name");
        File.Delete(Path.Combine(_root, "App\\old.cs"));
        Write("App/new.cs", "one\ntwo\nthree\nfour\nfive\n");

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        KeyValuePair<string, string> rename = Assert.Single(change.Renames);
        Assert.Equal("App/new.cs", rename.Key);
        Assert.Equal("App\\old.cs", rename.Value);
        Assert.Equal("App\\old.cs", change.GetBasePath("App/new.cs"));
        Assert.Equal(
            "one\ntwo\nthree\nfour\nfive\n",
            await GitChanges.ReadAtAsync(_root, change.BaseSha, change.GetBasePath("App/new.cs")!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ModifiedFileNamedWithABackslash_GetBasePathReturnsTheRawNameAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a path separator on Windows");
        Write("App\\a.cs", "one\ntwo\nthree\nfour\nfive\n");
        await CommitOnBaseBranchAsync("backslash file");
        Write("App\\a.cs", "one\ntwo\nTHREE\nfour\nfive\n");

        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", static p => CSharpOnly(p), _temp, TestContext.Current.CancellationToken);

        Assert.Empty(change.Renames);
        Assert.Equal("App\\a.cs", change.GetBasePath("App/a.cs"));
        Assert.Equal("App\\a.cs", change.GetBasePath("App\\a.cs"));
    }
}
