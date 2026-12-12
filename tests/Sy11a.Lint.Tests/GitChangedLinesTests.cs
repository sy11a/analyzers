using System.Globalization;
using Sy11a.Gate.Affected;

namespace Sy11a.Lint.Tests;

public sealed class GitChangedLinesTests : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-lines-").FullName;
    private string _baseSha = string.Empty;

    public async ValueTask InitializeAsync()
    {
        await Git.InitAsync(_root);
        Write("mod.cs", "one\ntwo\nthree\nfour\nfive\n");
        Write("multi.cs", "1\n2\n3\n4\n5\n6\n");
        Write("del-lines.cs", "keep\nremove\nkeep2\n");
        Write("gone.cs", "x\ny\n");
        Write("dashes.cs", "one\n-- two\nthree\n");
        Write("a/inner.cs", "p\nq\nr\n");
        Write("é.cs", "first\nsecond\nthird\n");
        _ = await Git.RunAsync(_root, "add", "-A");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "initial");
        _baseSha = await Git.RunAsync(_root, "rev-parse", "HEAD");
    }

    public ValueTask DisposeAsync()
    {
        foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
        return ValueTask.CompletedTask;
    }

    private void Write(string relativePath, string content)
    {
        string full = Path.Combine(_root, relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private static void AssertRanges(ChangedLines lines, string path, params (int Start, int End)[] expected)
    {
        ChangedFileLines file = lines.Files[path];
        Assert.False(file.WholeFile);
        Assert.Equal(expected, file.Ranges.Select(static r => (r.StartLine, r.EndLine)));
    }

    // #317: a backslash is a legal file-name character off Windows. git's raw keys `a\b.cs` / `c\d.cs` must be found by the
    // '/' form every consumer looks them up with.
    [Fact]
    public async Task TrackedEditedAndUntrackedFilesWithBackslashNames_AreFoundBySlashLookupsAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a path separator on Windows");
        Write("a\\b.cs", "one\ntwo\nthree\n");
        string baseSha = await CommitAllAsync("backslash file");
        Write("a\\b.cs", "one\nTWO\nthree\n");
        Write("c\\d.cs", "x\ny\n");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        Assert.True(lines.IsChanged("a/b.cs"));
        Assert.True(lines.Touches("a/b.cs", 2, 2));
        Assert.False(lines.Touches("a/b.cs", 3, 3));
        Assert.True(lines.IsChanged("c/d.cs"));
        Assert.True(lines.IsWholeFile("c/d.cs"));
        Assert.True(lines.Touches("c/d.cs", 99, 99));
        Assert.Equal(["a/b.cs", "c/d.cs"], lines.Files.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public async Task ModifiedLine_GivesItsHeadRangeAsync()
    {
        Write("mod.cs", "one\nTWO\nthree\nfour\nfive\n");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, _baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        Assert.Equal("mod.cs", Assert.Single(lines.Files).Key);
        AssertRanges(lines, "mod.cs", (2, 2));
    }

    [Fact]
    public async Task MultiLineHunk_GivesStartToStartPlusCountMinusOneAsync()
    {
        Write("multi.cs", "1\n2\nA\nB\nC\n6\n");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, _baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        AssertRanges(lines, "multi.cs", (3, 5));
    }

    [Fact]
    public async Task SeparateHunks_GiveSeparateRangesAsync()
    {
        Write("multi.cs", "A\n2\n3\n4\n5\nB\n");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, _baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        AssertRanges(lines, "multi.cs", (1, 1), (6, 6));
    }

    [Fact]
    public async Task PureDeletion_LeavesTheFileChangedWithNoRangesAsync()
    {
        Write("del-lines.cs", "keep\nkeep2\n");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, _baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        Assert.True(lines.IsChanged("del-lines.cs"));
        AssertRanges(lines, "del-lines.cs");
        Assert.False(lines.Touches("del-lines.cs", 1, 100));
    }

    [Fact]
    public async Task PureDeletionHunk_RecordsTheHeadSidePointAndNoRangeAsync()
    {
        Write("multi.cs", "1\n2\n3\n4\n");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, _baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        ChangedFileLines file = lines.Files["multi.cs"];
        Assert.Equal([4], file.Deletions);
        AssertRanges(lines, "multi.cs");
        Assert.False(lines.Touches("multi.cs", 1, 100));
        Assert.True(lines.TouchesOrDeletesWithin("multi.cs", 3, 5));
        Assert.False(lines.TouchesOrDeletesWithin("multi.cs", 1, 4));
    }

    [Fact]
    public async Task RemovedLineStartingWithDashesInAPureDeletionHunk_IsNotAFileHeaderAsync()
    {
        Write("dashes.cs", "one\nthree\n");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, _baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        Assert.Equal("dashes.cs", Assert.Single(lines.Files).Key);
        Assert.Equal([1], lines.Files["dashes.cs"].Deletions);
        AssertRanges(lines, "dashes.cs");
    }

    [Fact]
    public async Task NewCommittedFile_IsWholeFileAsync()
    {
        Write("added.cs", "a\nb\n");
        _ = await Git.RunAsync(_root, "add", "added.cs");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "add");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, _baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        Assert.True(lines.Files["added.cs"].WholeFile);
        Assert.True(lines.Touches("added.cs", 1, 1));
    }

    [Fact]
    public async Task UntrackedFile_IsWholeFileAsync()
    {
        Write("untracked.cs", "a\nb\n");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, _baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        Assert.True(lines.Files["untracked.cs"].WholeFile);
    }

    [Fact]
    public async Task DeletedFile_IsChangedWithNoRangesAsync()
    {
        File.Delete(Path.Combine(_root, "gone.cs"));

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, _baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        Assert.True(lines.IsChanged("gone.cs"));
        AssertRanges(lines, "gone.cs");
    }

    [Fact]
    public async Task RemovedLineStartingWithDashesAndAddedLineStartingWithPluses_DoNotConfuseTheParserAsync()
    {
        Write("dashes.cs", "one\nthree\n++ four\n");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, _baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        Assert.Equal("dashes.cs", Assert.Single(lines.Files).Key);
        AssertRanges(lines, "dashes.cs", (3, 3));
    }

    [Theory]
    [InlineData("diff.noprefix", "true")]
    [InlineData("diff.mnemonicPrefix", "true")]
    [InlineData("diff.relative", "true")]
    public async Task DiffFormatGitConfig_DoesNotChangeTheResultAsync(string key, string value)
    {
        _ = await Git.RunAsync(_root, "config", key, value);
        Write("mod.cs", "one\nTWO\nthree\nfour\nfive\n");
        Write("a/inner.cs", "p\nQ\nr\n");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, _baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        Assert.Equal(2, lines.Files.Count);
        AssertRanges(lines, "mod.cs", (2, 2));
        AssertRanges(lines, "a/inner.cs", (2, 2));
    }

    [Fact]
    public async Task NonAsciiFileName_ComesBackUnquotedAsync()
    {
        Write("é.cs", "first\nSECOND\nthird\n");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, _baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        Assert.Equal("é.cs", Assert.Single(lines.Files).Key);
        AssertRanges(lines, "é.cs", (2, 2));
    }

    [Fact]
    public async Task ReadAt_ReturnsTheBaseTextOfAChangedFileAsync()
    {
        Write("mod.cs", "one\nTWO\nthree\nfour\nfive\n");

        string? text = await GitChanges.ReadAtAsync(_root, _baseSha, "mod.cs", TestContext.Current.CancellationToken);

        Assert.Equal("one\ntwo\nthree\nfour\nfive\n", text);
    }

    [Fact]
    public async Task ReadAt_ReturnsNullForAPathNewSinceTheBaseAsync()
    {
        Write("added.cs", "a\n");
        _ = await Git.RunAsync(_root, "add", "added.cs");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "add");

        string? text = await GitChanges.ReadAtAsync(_root, _baseSha, "added.cs", TestContext.Current.CancellationToken);

        Assert.Null(text);
    }

    [Fact]
    public async Task ListFilesAt_ListsTheCommitsFilesIncludingNestedOnesAndNoUntrackedFileAsync()
    {
        Write("untracked.cs", "a\n");

        IReadOnlyList<string> files = await GitChanges.ListFilesAtAsync(_root, _baseSha, TestContext.Current.CancellationToken);

        string[] expected = ["a/inner.cs", "dashes.cs", "del-lines.cs", "gone.cs", "mod.cs", "multi.cs", "é.cs"];
        Assert.Equal(expected, files.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.DoesNotContain("untracked.cs", files, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ListWorkingTreeFiles_IncludesTrackedAndUntrackedFilesAsync()
    {
        Write("untracked.cs", "a\n");

        IReadOnlyList<string> files = await GitChanges.ListWorkingTreeFilesAsync(_root, TestContext.Current.CancellationToken);

        Assert.Contains("mod.cs", files, StringComparer.Ordinal);
        Assert.Contains("a/inner.cs", files, StringComparer.Ordinal);
        Assert.Contains("untracked.cs", files, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ListWorkingTreeFiles_ExcludesAnIgnoredFileAsync()
    {
        Write(".gitignore", "ignored.cs\n");
        Write("ignored.cs", "a\n");

        IReadOnlyList<string> files = await GitChanges.ListWorkingTreeFilesAsync(_root, TestContext.Current.CancellationToken);

        Assert.DoesNotContain("ignored.cs", files, StringComparer.Ordinal);
        Assert.Contains(".gitignore", files, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ListWorkingTreeFiles_ExcludesATrackedFileDeletedFromTheWorkingTreeAsync()
    {
        File.Delete(Path.Combine(_root, "gone.cs"));

        IReadOnlyList<string> files = await GitChanges.ListWorkingTreeFilesAsync(_root, TestContext.Current.CancellationToken);

        Assert.DoesNotContain("gone.cs", files, StringComparer.Ordinal);
        Assert.Contains("mod.cs", files, StringComparer.Ordinal);
    }

    private static string LongContent(string line5 = "line 5 of the original file")
    {
        string[] lines = [.. Enumerable.Range(1, 20).Select(static i => "line " + i.ToString(CultureInfo.InvariantCulture) + " of the original file")];
        lines[4] = line5;
        return string.Join('\n', lines) + "\n";
    }

    // A base commit holding a file long enough that one edited line stays well above
    // git's 50% rename similarity; returns the new base sha.
    private async Task<string> CommitLongFileAsync(string path)
    {
        Write(path, LongContent());
        _ = await Git.RunAsync(_root, "add", path);
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "long");
        return await Git.RunAsync(_root, "rev-parse", "HEAD");
    }

    private async Task<ChangedLines> RenameWithEditAsync(string baseSha, bool? detectRenames)
    {
        _ = await Git.RunAsync(_root, "mv", "long.cs", "moved.cs");
        Write("moved.cs", LongContent("line 5 EDITED"));
        CancellationToken ct = TestContext.Current.CancellationToken;
        return detectRenames is { } detect
            ? await GitChanges.GetChangedLinesAsync(_root, baseSha, detect, ct)
            : await GitChanges.GetChangedLinesAsync(_root, baseSha, detectRenames: false, ct);
    }

    [Fact]
    public async Task RenameWithAnEdit_DetectRenames_ReportsOnlyTheNewPathWithItsEditedRangeAsync()
    {
        string baseSha = await CommitLongFileAsync("long.cs");

        ChangedLines lines = await RenameWithEditAsync(baseSha, detectRenames: true);

        Assert.Equal("moved.cs", Assert.Single(lines.Files).Key);
        AssertRanges(lines, "moved.cs", (5, 5));
        Assert.False(lines.IsChanged("long.cs"));
    }

    [Fact]
    public async Task PureRename_DetectRenames_ReportsTheNewPathWithNoRangesAsync()
    {
        _ = await Git.RunAsync(_root, "mv", "mod.cs", "renamed.cs");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(
            _root, _baseSha, detectRenames: true, TestContext.Current.CancellationToken);

        Assert.Equal("renamed.cs", Assert.Single(lines.Files).Key);
        Assert.True(lines.IsChanged("renamed.cs"));
        AssertRanges(lines, "renamed.cs");
        Assert.Empty(lines.Files["renamed.cs"].Deletions);
        Assert.False(lines.IsChanged("mod.cs"));
    }

    [Fact]
    public async Task RenameWithAnEdit_WithoutDetectRenames_IsAWholeFileAdditionPlusADeletionAsync()
    {
        string baseSha = await CommitLongFileAsync("long.cs");

        ChangedLines lines = await RenameWithEditAsync(baseSha, detectRenames: null);

        Assert.Equal(2, lines.Files.Count);
        Assert.True(lines.Files["moved.cs"].WholeFile);
        Assert.True(lines.IsChanged("long.cs"));
        AssertRanges(lines, "long.cs");
    }

    [Fact]
    public async Task CommittedPureRename_DetectRenames_BehavesLikeAWorkingTreeRenameAsync()
    {
        _ = await Git.RunAsync(_root, "mv", "mod.cs", "renamed.cs");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "rename");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(
            _root, _baseSha, detectRenames: true, TestContext.Current.CancellationToken);

        Assert.Equal("renamed.cs", Assert.Single(lines.Files).Key);
        AssertRanges(lines, "renamed.cs");
        Assert.Empty(lines.Files["renamed.cs"].Deletions);
        Assert.False(lines.IsChanged("mod.cs"));
    }

    [Fact]
    public async Task PureRenameToANonAsciiPathWithASpace_DetectRenames_ComesBackUnquotedAsync()
    {
        _ = await Git.RunAsync(_root, "mv", "mod.cs", "é moved.cs");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(
            _root, _baseSha, detectRenames: true, TestContext.Current.CancellationToken);

        Assert.Equal("é moved.cs", Assert.Single(lines.Files).Key);
        AssertRanges(lines, "é moved.cs");
    }

    [Fact]
    public async Task RenameWithAnEditedLineReadingRenameTo_DetectRenames_DoesNotChangeThePathAsync()
    {
        // Regression guard only: with -U0 every hunk body line starts with '+', '-' or '\',
        // so a body line can never be mistaken for a "rename to" header anyway.
        Write("long.cs", LongContent("rename to evil-old.cs"));
        _ = await Git.RunAsync(_root, "add", "long.cs");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "long");
        string baseSha = await Git.RunAsync(_root, "rev-parse", "HEAD");
        _ = await Git.RunAsync(_root, "mv", "long.cs", "moved.cs");
        Write("moved.cs", LongContent("rename to evil.cs"));

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(
            _root, baseSha, detectRenames: true, TestContext.Current.CancellationToken);

        Assert.Equal("moved.cs", Assert.Single(lines.Files).Key);
        AssertRanges(lines, "moved.cs", (5, 5));
        Assert.False(lines.IsChanged("evil.cs"));
        Assert.False(lines.IsChanged("long.cs"));
    }

    [Fact]
    public async Task PureRenameIntoASubdirectory_DetectRenames_ReportsTheFullNewPathAsync()
    {
        _ = Directory.CreateDirectory(Path.Combine(_root, "sub", "dir"));
        _ = await Git.RunAsync(_root, "mv", "mod.cs", "sub/dir/mod.cs");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(
            _root, _baseSha, detectRenames: true, TestContext.Current.CancellationToken);

        Assert.Equal("sub/dir/mod.cs", Assert.Single(lines.Files).Key);
        AssertRanges(lines, "sub/dir/mod.cs");
        Assert.False(lines.IsChanged("mod.cs"));
    }

    [Fact]
    public async Task RenameWithAnEditIntoASubdirectory_DetectRenames_ReportsTheFullNewPathAndRangeAsync()
    {
        string baseSha = await CommitLongFileAsync("long.cs");
        _ = Directory.CreateDirectory(Path.Combine(_root, "sub", "dir"));
        _ = await Git.RunAsync(_root, "mv", "long.cs", "sub/dir/long.cs");
        Write("sub/dir/long.cs", LongContent("line 5 EDITED"));

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(
            _root, baseSha, detectRenames: true, TestContext.Current.CancellationToken);

        Assert.Equal("sub/dir/long.cs", Assert.Single(lines.Files).Key);
        AssertRanges(lines, "sub/dir/long.cs", (5, 5));
    }

    [Theory]
    [InlineData("quo\"te.cs")]
    [InlineData("back\\slash.cs")]
    [InlineData("tab\tname.cs")]
    public async Task PureRenameToAQuotedPath_DetectRenames_ComesBackDecodedAsync(string newName)
    {
        _ = await Git.RunAsync(_root, "mv", "mod.cs", newName);

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(
            _root, _baseSha, detectRenames: true, TestContext.Current.CancellationToken);

        // ChangedLines keys are '/'-separated on every OS, so the backslash of `back\slash.cs` comes back as `back/slash.cs`.
        string key = newName.Replace('\\', '/');
        Assert.Equal(key, Assert.Single(lines.Files).Key);
        AssertRanges(lines, key);
        Assert.True(lines.IsChanged(newName));
        Assert.False(lines.IsChanged("mod.cs"));
    }

    [Theory]
    [InlineData("a b\".cs")]
    [InlineData("tab\tname.cs")]
    [InlineData("a b.cs")]
    public async Task RenameWithAnEditToAPathGitPadsWithATab_DetectRenames_ComesBackDecodedAsync(string newName)
    {
        string baseSha = await CommitLongFileAsync("long.cs");
        _ = await Git.RunAsync(_root, "mv", "long.cs", newName);
        Write(newName, LongContent("line 5 EDITED"));

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(
            _root, baseSha, detectRenames: true, TestContext.Current.CancellationToken);

        Assert.Equal(newName, Assert.Single(lines.Files).Key);
        AssertRanges(lines, newName, (5, 5));
        Assert.False(lines.IsChanged("long.cs"));
    }

    [Theory]
    [InlineData("a b\".cs")]
    [InlineData("tab\tname.cs")]
    [InlineData("a b.cs")]
    public async Task NewCommittedFileWithAPathGitPadsWithATab_ComesBackDecodedAndWholeFileAsync(string name)
    {
        Write(name, "a\nb\n");
        _ = await Git.RunAsync(_root, "add", name);
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "add");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, _baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        Assert.Equal(name, Assert.Single(lines.Files).Key);
        Assert.True(lines.Files[name].WholeFile);
    }

    [Fact]
    public async Task PureRenameOutOfASubdirectory_DetectRenames_ReportsOnlyTheNewPathAsync()
    {
        Write("sub/x.cs", "a\nb\nc\n");
        _ = await Git.RunAsync(_root, "add", "sub/x.cs");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "sub");
        string baseSha = await Git.RunAsync(_root, "rev-parse", "HEAD");
        _ = await Git.RunAsync(_root, "mv", "sub/x.cs", "x.cs");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(
            _root, baseSha, detectRenames: true, TestContext.Current.CancellationToken);

        Assert.Equal("x.cs", Assert.Single(lines.Files).Key);
        AssertRanges(lines, "x.cs");
        Assert.False(lines.IsChanged("sub/x.cs"));
    }

    [Fact]
    public async Task PlainFileMoveWithoutGit_DetectRenames_IsAWholeFileAdditionPlusADeletionAsync()
    {
        File.Move(Path.Combine(_root, "mod.cs"), Path.Combine(_root, "moved.cs"));

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(
            _root, _baseSha, detectRenames: true, TestContext.Current.CancellationToken);

        Assert.Equal(2, lines.Files.Count);
        Assert.True(lines.Files["moved.cs"].WholeFile);
        Assert.True(lines.IsChanged("mod.cs"));
        AssertRanges(lines, "mod.cs");
    }

    // #761: the temp directory is handed in, so a directory inside the repository is refused - the index copy and the objects
    // would land in its tree.
    [Fact]
    public async Task TheTempIndexEntry_ATempDirectoryInsideTheRepository_IsRefusedAsync()
    {
        string inside = Directory.CreateDirectory(Path.Combine(_root, "temp-inside")).FullName;

        AffectedException exception = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.GetChangedLinesThroughTempIndexAsync(_root, _baseSha, inside, TestContext.Current.CancellationToken));

        Assert.Contains("lies inside the repository", exception.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(inside));
    }

    // #731: the overload with a temp directory (GetChangedLinesThroughTempIndexAsync) pairs an unstaged plain mv (the new
    // path untracked) through a temp index; this arranges that move with an edit.
    private async Task<string> PlainMoveWithEditAsync()
    {
        string baseSha = await CommitLongFileAsync("long.cs");
        File.Move(Path.Combine(_root, "long.cs"), Path.Combine(_root, "moved.cs"));
        Write("moved.cs", LongContent("line 5 EDITED"));
        return baseSha;
    }

    private static void AssertOnlyPath(ChangedLines lines, string newPath, string oldPath, params (int Start, int End)[] expected)
    {
        Assert.Equal(newPath, Assert.Single(lines.Files).Key);
        AssertRanges(lines, newPath, expected);
        Assert.False(lines.IsChanged(oldPath));
    }

    private static void AssertWholeFileNoRanges(ChangedLines lines, string path)
    {
        Assert.True(lines.Files[path].WholeFile);
        Assert.Empty(lines.Files[path].Ranges);
    }

    private async Task<(ChangedLines Lines, string TempEntries)> NestedRepositoryAlongsideAPlainMoveAsync(bool withCommit)
    {
        string baseSha = await PlainMoveWithEditAsync();
        string nested = Path.Combine(_root, "nested");
        await Git.InitAsync(nested);
        Write("nested/inner.cs", "a\nb\n");
        if (withCommit)
        {
            _ = await Git.RunAsync(nested, "add", "-A");
            _ = await Git.RunAsync(nested, "commit", "-q", "-m", "inner");
        }

        using TempRoot temp = new();
        ChangedLines lines = await GitChanges.GetChangedLinesThroughTempIndexAsync(_root, baseSha, temp.Path, TestContext.Current.CancellationToken);
        return (lines, string.Join('\n', temp.Entries()));
    }

    [Fact]
    public async Task PlainMoveWithAnEdit_TempIndex_ReportsOnlyTheNewPathWithItsEditedRangeAsync()
    {
        string baseSha = await PlainMoveWithEditAsync();
        using TempRoot temp = new();

        ChangedLines lines = await GitChanges.GetChangedLinesThroughTempIndexAsync(_root, baseSha, temp.Path, TestContext.Current.CancellationToken);

        AssertOnlyPath(lines, "moved.cs", "long.cs", (5, 5));
        Assert.False(lines.IsWholeFile("moved.cs"));
    }

    [Fact]
    public async Task PlainPureMove_TempIndex_ReportsTheNewPathWithNoRangesAsync()
    {
        File.Move(Path.Combine(_root, "mod.cs"), Path.Combine(_root, "renamed.cs"));
        using TempRoot temp = new();

        ChangedLines lines = await GitChanges.GetChangedLinesThroughTempIndexAsync(_root, _baseSha, temp.Path, TestContext.Current.CancellationToken);

        AssertOnlyPath(lines, "renamed.cs", "mod.cs");
    }

    [Fact]
    public async Task PlainMoveBelowHalfSimilarity_TempIndex_IsAWholeFileAdditionAsync()
    {
        string baseSha = await CommitLongFileAsync("long.cs");
        File.Move(Path.Combine(_root, "long.cs"), Path.Combine(_root, "moved.cs"));
        Write("moved.cs", string.Concat(Enumerable.Range(1, 20).Select(static i => "entirely different " + i.ToString(CultureInfo.InvariantCulture) + " text\n")));
        using TempRoot temp = new();

        ChangedLines lines = await GitChanges.GetChangedLinesThroughTempIndexAsync(_root, baseSha, temp.Path, TestContext.Current.CancellationToken);

        AssertWholeFileNoRanges(lines, "moved.cs");
        Assert.True(lines.IsChanged("long.cs"));
        AssertRanges(lines, "long.cs");
    }

    [Fact]
    public async Task NewUntrackedFileAndEmptyUntrackedFile_TempIndex_AreWholeFileWithNoRangesAsync()
    {
        Write("fresh.cs", "a\nb\nc\n");
        Write("empty.cs", string.Empty);
        using TempRoot temp = new();

        ChangedLines lines = await GitChanges.GetChangedLinesThroughTempIndexAsync(_root, _baseSha, temp.Path, TestContext.Current.CancellationToken);

        Assert.Equal(["empty.cs", "fresh.cs"], lines.Files.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.All(lines.Files.Values, static f =>
        {
            Assert.True(f.WholeFile);
            Assert.Empty(f.Ranges);
        });
    }

    [Fact]
    public async Task PlainMoveAlongsideAnUnrelatedNewFile_TempIndex_PairsTheMoveAndKeepsTheNewFileWholeAsync()
    {
        string baseSha = await PlainMoveWithEditAsync();
        Write("fresh.cs", "a\nb\nc\n");
        using TempRoot temp = new();

        ChangedLines lines = await GitChanges.GetChangedLinesThroughTempIndexAsync(_root, baseSha, temp.Path, TestContext.Current.CancellationToken);

        AssertRanges(lines, "moved.cs", (5, 5));
        Assert.True(lines.Files["fresh.cs"].WholeFile);
        Assert.Equal(2, lines.Files.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UntrackedNestedRepository_TempIndex_DoesNotFailIsWholeFileHasNoGitlinkEntryAndPairsTheMoveAsync(bool withCommit)
    {
        (ChangedLines lines, string tempEntries) = await NestedRepositoryAlongsideAPlainMoveAsync(withCommit);

        AssertRanges(lines, "moved.cs", (5, 5));
        AssertWholeFileNoRanges(lines, "nested/");
        Assert.DoesNotContain("nested", lines.Files.Keys, StringComparer.Ordinal);
        Assert.Equal(2, lines.Files.Count);
        Assert.Equal(string.Empty, tempEntries);
    }

    [Fact]
    public async Task MissingTempDirectory_Throws_AndCreatesNothingAsync()
    {
        string missing = Path.Combine(_root, "..", "sy11a-lines-missing-" + Guid.NewGuid().ToString("N"), "deeper");

        _ = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.GetChangedLinesThroughTempIndexAsync(_root, _baseSha, missing, TestContext.Current.CancellationToken));

        Assert.False(Directory.Exists(missing));
        Assert.False(Directory.Exists(Path.GetDirectoryName(missing)));
    }

    [Fact]
    public async Task PlainMove_TempIndex_WritesNothingIntoTheRepositoryAndLeavesNothingInTheTempDirectoryAsync()
    {
        string baseSha = await PlainMoveWithEditAsync();
        Write("fresh.cs", "a\nb\nc\n");
        using TempRoot temp = new();
        byte[] indexBefore = await File.ReadAllBytesAsync(Path.Combine(_root, ".git", "index"), TestContext.Current.CancellationToken);
        string[] gitFilesBefore = GitFiles();
        string[] objectsBefore = ObjectFiles();
        Assert.NotEmpty(objectsBefore);

        ChangedLines lines = await GitChanges.GetChangedLinesThroughTempIndexAsync(_root, baseSha, temp.Path, TestContext.Current.CancellationToken);

        AssertRanges(lines, "moved.cs", (5, 5));
        Assert.Equal(indexBefore, await File.ReadAllBytesAsync(Path.Combine(_root, ".git", "index"), TestContext.Current.CancellationToken));
        Assert.Equal(objectsBefore, ObjectFiles());
        Assert.Equal(gitFilesBefore, GitFiles());
        Assert.Empty(temp.Entries());
        // The real index still knows neither new path: nothing was added, not even as intent-to-add.
        Assert.Equal(string.Empty, await Git.RunAsync(_root, "diff", "--name-only", "--cached", "--diff-filter=A"));
        Assert.Contains("?? moved.cs", await Git.RunAsync(_root, "status", "--porcelain"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FailedRead_TempIndex_LeavesNothingInTheTempDirectoryAsync()
    {
        using TempRoot temp = new();

        _ = await Assert.ThrowsAnyAsync<Exception>(
            async () => await GitChanges.GetChangedLinesThroughTempIndexAsync(_root, "no-such-ref-for-sure", temp.Path, TestContext.Current.CancellationToken));

        Assert.Empty(temp.Entries());
    }

    private static string[] LeftoverTempRoots(string prefix)
        => [.. Directory.EnumerateDirectories(Path.GetFullPath(Path.GetTempPath()), prefix + "*")];

    [Fact]
    public async Task PairingMoves_APlainMoveWithAnEdit_GivesThePairedResultAndLeavesNoTempRootAsync()
    {
        string baseSha = await PlainMoveWithEditAsync();
        string prefix = "sy11a-pairing-" + Guid.NewGuid().ToString("N") + "-";

        ChangedLines lines = await GitChanges.GetChangedLinesPairingMovesAsync(_root, baseSha, prefix, TestContext.Current.CancellationToken);

        AssertOnlyPath(lines, "moved.cs", "long.cs", (5, 5));
        Assert.Empty(LeftoverTempRoots(prefix));
    }

    [Theory]
    [InlineData("no-such-ref-for-sure")]
    [InlineData("--oops")]
    public async Task PairingMoves_AFailedReadOrAnOptionLookingBase_ThrowsAndLeavesNoTempRootAsync(string baseSha)
    {
        string prefix = "sy11a-pairing-" + Guid.NewGuid().ToString("N") + "-";

        _ = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.GetChangedLinesPairingMovesAsync(_root, baseSha, prefix, TestContext.Current.CancellationToken));

        Assert.Empty(LeftoverTempRoots(prefix));
    }

    private string[] ObjectFiles()
    {
        return [.. Directory.EnumerateFiles(Path.Combine(_root, ".git", "objects"), "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(_root, f))
                .Order(StringComparer.Ordinal),];
    }

    // Every file under .git but the ones git itself rewrites on a read (none here): a new file anywhere, hooks included, shows.
    private string[] GitFiles()
    {
        return [.. Directory.EnumerateFiles(Path.Combine(_root, ".git"), "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(_root, f))
                .Order(StringComparer.Ordinal),];
    }

    private sealed class TempRoot : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("sy11a-lines-temp-").FullName;

        public string[] Entries() => [.. Directory.EnumerateFileSystemEntries(Path, "*", SearchOption.AllDirectories)];

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    [Theory]
    [InlineData("x y.cs")]
    [InlineData("a b\".cs")]
    public async Task DeletedCommittedFileWithAPathGitPadsWithATab_ComesBackDecodedWithNoRangesAsync(string name)
    {
        Write(name, "a\nb\n");
        _ = await Git.RunAsync(_root, "add", name);
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "add");
        string baseSha = await Git.RunAsync(_root, "rev-parse", "HEAD");
        File.Delete(Path.Combine(_root, name));

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        Assert.Equal(name, Assert.Single(lines.Files).Key);
        Assert.True(lines.IsChanged(name));
        AssertRanges(lines, name);
    }

    [Fact]
    public async Task ReadAt_ReturnsNullForAnUntrackedPathAsync()
    {
        Write("untracked.cs", "a\n");

        string? text = await GitChanges.ReadAtAsync(_root, _baseSha, "untracked.cs", TestContext.Current.CancellationToken);

        Assert.Null(text);
    }

    // #1246 follow-up: a submodule the diff moved to another commit is a gitlink entry (mode 160000) and is flagged, so
    // the import widening can treat every tracked file under it as new; the gitlink lives in the index only (an empty,
    // unpopulated directory), the shape a fresh clone without `submodule update` has.
    [Fact]
    public async Task AGitlinkMovedToAnotherCommit_IsFlaggedAsAGitlinkAsync()
    {
        string first = await Git.RunAsync(_root, "rev-parse", "HEAD");
        _ = await Git.RunAsync(_root, "commit", "-q", "--allow-empty", "-m", "second");
        string second = await Git.RunAsync(_root, "rev-parse", "HEAD");
        _ = Directory.CreateDirectory(Path.Combine(_root, "sub"));
        _ = await Git.RunAsync(_root, "update-index", "--add", "--cacheinfo", "160000," + first + ",sub");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "gitlink");
        string baseSha = await Git.RunAsync(_root, "rev-parse", "HEAD");
        _ = await Git.RunAsync(_root, "update-index", "--cacheinfo", "160000," + second + ",sub");
        Write("mod.cs", "one\nTWO\nthree\nfour\nfive\n");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        Assert.True(lines.Files["sub"].IsGitlink);
        Assert.False(lines.Files["mod.cs"].IsGitlink);
        Assert.True(lines.IsUnderChangedGitlink("sub/eng/tier.props"));
        Assert.False(lines.IsUnderChangedGitlink("mod.cs"));
    }

    // An added gitlink (`new file mode 160000`) is flagged too.
    [Fact]
    public async Task AnAddedGitlink_IsFlaggedAsAGitlinkAsync()
    {
        string first = await Git.RunAsync(_root, "rev-parse", "HEAD");
        _ = Directory.CreateDirectory(Path.Combine(_root, "sub"));
        _ = await Git.RunAsync(_root, "update-index", "--add", "--cacheinfo", "160000," + first + ",sub");

        ChangedLines lines = await GitChanges.GetChangedLinesAsync(_root, _baseSha, detectRenames: false, TestContext.Current.CancellationToken);

        Assert.True(lines.Files["sub"].IsGitlink);
        Assert.True(lines.IsUnderChangedGitlink("sub/x.props"));
    }

    private async Task<string> CommitAllAsync(string message)
    {
        _ = await Git.RunAsync(_root, "add", "-A");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", message);
        return await Git.RunAsync(_root, "rev-parse", "HEAD");
    }

    // #766: in a sparse checkout git add refuses a path outside the cone unless it gets --sparse.
    private async Task<string> CommitInAndOutThenSparseCheckoutAsync(bool coneSparseIndex = false)
    {
        Write("in/kept.cs", LongContent());
        Write("out/other.cs", "o\n");
        Write("out/deep/x.cs", "x\n");
        string baseSha = await CommitAllAsync("in and out");
        string[] sparseArguments = coneSparseIndex
            ? ["sparse-checkout", "set", "--cone", "--sparse-index", "in"]
            : ["sparse-checkout", "set", "--no-cone", "/in/"];
        _ = await Git.RunAsync(_root, sparseArguments);
        Assert.False(File.Exists(Path.Combine(_root, "out", "other.cs")));
        Assert.False(File.Exists(Path.Combine(_root, "out", "deep", "x.cs")));
        return baseSha;
    }

    // A fresh temp-index prefix of the sparse rows.
    private static string SparsePrefix() => "sy11a-sparse-" + Guid.NewGuid().ToString("N") + "-";

    // The last case is the cone + sparse-index one: an untracked file under an out-of-cone directory that has tracked files
    // (git add --sparse -N crashed there), and the real index must stay untouched.
    [Theory]
    [InlineData("out/new.cs", false)]
    [InlineData("in/new.cs", false)]
    [InlineData("in/new.cs", true)]
    [InlineData("out/new.cs", true)]
    [InlineData("out/deep/new.txt", true)]
    public async Task PairingMoves_AnUntrackedFileInOrOutsideTheSparseCone_IsWholeFileAsync(string path, bool coneSparseIndex)
    {
        string baseSha = await CommitInAndOutThenSparseCheckoutAsync(coneSparseIndex);
        Write(path, "a\nb\n");
        string indexPath = Path.Combine(_root, ".git", "index");
        byte[] indexBefore = await File.ReadAllBytesAsync(indexPath, TestContext.Current.CancellationToken);

        ChangedLines lines = await GitChanges.GetChangedLinesPairingMovesAsync(_root, baseSha, SparsePrefix(), TestContext.Current.CancellationToken);

        Assert.True(lines.Files[path].WholeFile);
        Assert.Equal(indexBefore, await File.ReadAllBytesAsync(indexPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PairingMoves_APlainMoveInsideTheSparseCone_StillPairsAsARenameAsync()
    {
        string baseSha = await CommitInAndOutThenSparseCheckoutAsync();
        File.Move(Path.Combine(_root, "in", "kept.cs"), Path.Combine(_root, "in", "moved.cs"));
        Write("in/moved.cs", LongContent("line 5 EDITED"));
        Write("out/new.cs", "a\n");

        ChangedLines lines = await GitChanges.GetChangedLinesPairingMovesAsync(_root, baseSha, SparsePrefix(), TestContext.Current.CancellationToken);

        AssertRanges(lines, "in/moved.cs", (5, 5));
        Assert.False(lines.IsChanged("in/kept.cs"));
        Assert.True(lines.Files["out/new.cs"].WholeFile);
    }

    [Fact]
    public async Task PairingMoves_AnUntrackedFileInAnOrdinaryRepository_IsWholeFileAsync()
    {
        Write("plain/new.cs", "a\nb\n");

        ChangedLines lines = await GitChanges.GetChangedLinesPairingMovesAsync(_root, _baseSha, SparsePrefix(), TestContext.Current.CancellationToken);

        Assert.True(lines.Files["plain/new.cs"].WholeFile);
    }
}
