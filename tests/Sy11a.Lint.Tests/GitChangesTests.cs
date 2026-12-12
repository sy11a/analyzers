using Sy11a.Gate.Affected;

namespace Sy11a.Lint.Tests;

public sealed class GitChangesTests : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-git-").FullName;

    public async ValueTask InitializeAsync()
    {
        await Git.InitAsync(_root);
        Write("a.txt", "a");
        Write("b.txt", "b");
        Write("c.txt", "c");
        Write("sub/d.txt", "d");
        Write(".gitignore", "ignored.txt\n");
        _ = await Git.RunAsync(_root, "add", "-A");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "initial");
        await Git.SetOriginHeadAsync(_root);
        _ = await Git.RunAsync(_root, "checkout", "-q", "-b", "feature");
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

    [Fact]
    public async Task CommittedStagedUnstagedAndUntracked_AreAllListed_IgnoredIsNotAsync()
    {
        Write("a.txt", "a2");
        _ = await Git.RunAsync(_root, "commit", "-q", "-am", "committed");
        Write("b.txt", "b2");
        _ = await Git.RunAsync(_root, "add", "b.txt");
        Write("c.txt", "c2");
        Write("new.txt", "n");
        Write("ignored.txt", "i");

        ChangeSet changes = await GitChanges.GetAsync(_root, baseRef: null, TestContext.Current.CancellationToken);

        Assert.Equal(["a.txt", "b.txt", "c.txt", "new.txt"], changes.ChangedFiles);
        Assert.Equal("origin/master", changes.BaseRef);
        Assert.Equal(await Git.RunAsync(_root, "rev-parse", "master"), changes.BaseSha);
    }

    [Fact]
    public async Task NewStagedFile_IsListedAsync()
    {
        Write("staged-new.txt", "n");
        _ = await Git.RunAsync(_root, "add", "staged-new.txt");

        ChangeSet changes = await GitChanges.GetAsync(_root, baseRef: null, TestContext.Current.CancellationToken);

        Assert.Equal(["staged-new.txt"], changes.ChangedFiles);
    }

    [Fact]
    public async Task Rename_ListsOldAndNewPathAsync()
    {
        _ = await Git.RunAsync(_root, "mv", "sub/d.txt", "sub/e.txt");

        ChangeSet changes = await GitChanges.GetAsync(_root, baseRef: null, TestContext.Current.CancellationToken);

        Assert.Equal(["sub/d.txt", "sub/e.txt"], changes.ChangedFiles);
    }

    [Fact]
    public async Task NoChanges_ListsNothingAsync()
    {
        ChangeSet changes = await GitChanges.GetAsync(_root, baseRef: null, TestContext.Current.CancellationToken);

        Assert.Empty(changes.ChangedFiles);
    }

    [Fact]
    public async Task BaseOverride_ReplacesOriginHeadAsync()
    {
        Write("a.txt", "a2");
        _ = await Git.RunAsync(_root, "commit", "-q", "-am", "committed");

        ChangeSet byDefault = await GitChanges.GetAsync(_root, baseRef: null, TestContext.Current.CancellationToken);
        ChangeSet overridden = await GitChanges.GetAsync(_root, "HEAD", TestContext.Current.CancellationToken);

        Assert.Equal(["a.txt"], byDefault.ChangedFiles);
        Assert.Equal("HEAD", overridden.BaseRef);
        Assert.Equal(await Git.RunAsync(_root, "rev-parse", "HEAD"), overridden.BaseSha);
        Assert.Empty(overridden.ChangedFiles);
    }

    [Fact]
    public async Task BaseOverride_WorksWithoutOriginHeadAsync()
    {
        _ = await Git.RunAsync(_root, "symbolic-ref", "--delete", "refs/remotes/origin/HEAD");
        Write("a.txt", "a2");

        ChangeSet changes = await GitChanges.GetAsync(_root, "master", TestContext.Current.CancellationToken);

        Assert.Equal(["a.txt"], changes.ChangedFiles);
    }

    [Fact]
    public async Task NoOriginHead_ThrowsWithHintAsync()
    {
        _ = await Git.RunAsync(_root, "symbolic-ref", "--delete", "refs/remotes/origin/HEAD");

        AffectedException exception = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.GetAsync(_root, baseRef: null, TestContext.Current.CancellationToken));

        Assert.Contains("set-head", exception.Message, StringComparison.Ordinal);
        Assert.Contains("--base", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingBaseRef_ThrowsAsync()
    {
        _ = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.GetAsync(_root, "no-such-ref", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UnrelatedHistories_ThrowWithHintAsync()
    {
        _ = await Git.RunAsync(_root, "checkout", "-q", "--orphan", "lonely");
        _ = await Git.RunAsync(_root, "commit", "-q", "--allow-empty", "-m", "unrelated");
        _ = await Git.RunAsync(_root, "checkout", "-q", "-f", "feature");

        AffectedException exception = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.GetAsync(_root, "lonely", TestContext.Current.CancellationToken));

        Assert.Contains("fetch-depth: 0", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BaseRefStartingWithDash_IsRejectedAsync()
    {
        _ = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.GetAsync(_root, "--output=x", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task NotARepository_ThrowsAsync()
    {
        string plain = Directory.CreateTempSubdirectory("sy11a-nogit-").FullName;
        try
        {
            _ = await Assert.ThrowsAsync<AffectedException>(
                async () => await GitChanges.GetAsync(plain, baseRef: null, TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(plain, recursive: true);
        }
    }

    // #1372: the change set of a gate tool's run leaves the untracked files under its own artifacts root out (the output of an
    // earlier run), so an earlier run's report alone is an empty change set.
    [Fact]
    public async Task OwnArtifactsTool_LeavesTheUntrackedFilesUnderItsOwnArtifactsRootOutAsync()
    {
        Write("artifacts/sy11a-test/check.sarif", "{}");
        Write("artifacts/sy11a-test/run/Lib.Tests/coverage.cobertura.0a1b.xml", "<coverage />");

        ChangeSet changes = await GitChanges.GetAsync(_root, baseRef: null, "sy11a-test", TestContext.Current.CancellationToken);

        Assert.Empty(changes.ChangedFiles);
        Assert.True(EmptyChangeSet.Holds(changes));
        Assert.Equal("origin/master", changes.BaseRef);
        Assert.Equal(await Git.RunAsync(_root, "rev-parse", "master"), changes.BaseSha);
    }

    // Only the untracked files: a file under the root that is tracked is the repository's own and still counts, changed in the
    // working tree or committed.
    [Fact]
    public async Task OwnArtifactsTool_ATrackedChangedFileUnderItsOwnArtifactsRootStillCountsAsync()
    {
        Write("artifacts/sy11a-test/baseline.json", "{}");
        Write("artifacts/sy11a-test/committed.json", "{}");
        _ = await Git.RunAsync(_root, "add", "-A");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "tracked artifacts");
        _ = await Git.RunAsync(_root, "update-ref", "refs/remotes/origin/master", "HEAD");
        Write("artifacts/sy11a-test/baseline.json", "{ \"changed\": true }");
        Write("artifacts/sy11a-test/committed.json", "{ \"committed\": true }");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "committed artifact", "--", "artifacts/sy11a-test/committed.json");
        Write("artifacts/sy11a-test/untracked.json", "{}");

        ChangeSet changes = await GitChanges.GetAsync(_root, baseRef: null, "sy11a-test", TestContext.Current.CancellationToken);

        Assert.Equal(["artifacts/sy11a-test/baseline.json", "artifacts/sy11a-test/committed.json"], changes.ChangedFiles);
    }

    // Only the tool's own root: another tool's artifacts root, a file right under artifacts/, a sibling folder whose name starts
    // with the tool's name, and a folder of the same name outside artifacts/ all still count.
    [Fact]
    public async Task OwnArtifactsTool_OtherArtifactsPathsStillCountAsync()
    {
        Write("artifacts/sy11a-test/check.sarif", "{}");
        Write("artifacts/sy11a-lint/check.sarif", "{}");
        Write("artifacts/sy11a-arch/check.sarif", "{}");
        Write("artifacts/other.txt", "o");
        Write("artifacts/sy11a-test-old/check.sarif", "{}");
        Write("sub/artifacts/sy11a-test/check.sarif", "{}");
        Write("sy11a-test/check.sarif", "{}");

        ChangeSet changes = await GitChanges.GetAsync(_root, baseRef: null, "sy11a-test", TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                "artifacts/other.txt",
                "artifacts/sy11a-arch/check.sarif",
                "artifacts/sy11a-lint/check.sarif",
                "artifacts/sy11a-test-old/check.sarif",
                "sub/artifacts/sy11a-test/check.sarif",
                "sy11a-test/check.sarif",
            ],
            changes.ChangedFiles);
        Assert.False(EmptyChangeSet.Holds(changes));
    }

    // The tool's own untracked output next to a real change: the change stays, the output goes.
    [Fact]
    public async Task OwnArtifactsTool_KeepsTheOtherChangesNextToItsOwnOutputAsync()
    {
        Write("a.txt", "a2");
        Write("artifacts/sy11a-lint/check.sarif", "{}");

        ChangeSet changes = await GitChanges.GetAsync(_root, baseRef: null, "sy11a-lint", TestContext.Current.CancellationToken);

        Assert.Equal(["a.txt"], changes.ChangedFiles);
    }

    // The three-argument call leaves nothing out: every tool's untracked artifacts count.
    [Fact]
    public async Task NoOwnArtifactsTool_LeavesNothingOutAsync()
    {
        Write("artifacts/sy11a-test/check.sarif", "{}");
        Write("artifacts/sy11a-lint/check.sarif", "{}");

        ChangeSet changes = await GitChanges.GetAsync(_root, baseRef: null, TestContext.Current.CancellationToken);

        Assert.Equal(["artifacts/sy11a-lint/check.sarif", "artifacts/sy11a-test/check.sarif"], changes.ChangedFiles);
    }

    // A tool name that is not one path segment is refused before git runs; a bad base still is the git failure.
    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("sy11a-test/run")]
    [InlineData("sy11a-test\\run")]
    public async Task OwnArtifactsTool_ANameThatIsNotOneSegmentIsRefusedAsync(string tool)
    {
        Write("artifacts/x/check.sarif", "{}");

        _ = await Assert.ThrowsAnyAsync<ArgumentException>(
            async () => await GitChanges.GetAsync(_root, baseRef: null, tool, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task OwnArtifactsTool_MissingBaseRef_ThrowsAsync()
    {
        _ = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.GetAsync(_root, "no-such-ref", "sy11a-test", TestContext.Current.CancellationToken));
    }

    // The prefix is tested on the raw git entry: an untracked file at the root whose NAME is `artifacts\sy11a-test\X.txt`
    // (a backslash is a file-name character on Linux) is not under the tool's root, and still counts (normalised to `/`).
    [Fact]
    public async Task OwnArtifactsTool_ARootFileNamedWithBackslashesStillCountsAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a backslash is a path separator on Windows, so the name is a nested path there");
        Write("artifacts\\sy11a-test\\X.txt", "x");
        Assert.True(File.Exists(Path.Combine(_root, "artifacts\\sy11a-test\\X.txt")));

        ChangeSet changes = await GitChanges.GetAsync(_root, baseRef: null, "sy11a-test", TestContext.Current.CancellationToken);

        Assert.Equal(["artifacts/sy11a-test/X.txt"], changes.ChangedFiles);
        Assert.False(EmptyChangeSet.Holds(changes));
    }

    // Fail closed: an untracked build input under the tool's own root (a full-build reason, a source or project file) is not
    // run output; it still counts, so the empty change set short-circuit does not fire.
    [Theory]
    [InlineData("artifacts/sy11a-test/Directory.Build.props")]
    [InlineData("artifacts/sy11a-test/Directory.Build.targets")]
    [InlineData("artifacts/sy11a-test/Directory.Packages.props")]
    [InlineData("artifacts/sy11a-test/global.json")]
    [InlineData("artifacts/sy11a-test/.editorconfig")]
    [InlineData("artifacts/sy11a-test/NuGet.config")]
    [InlineData("artifacts/sy11a-test/nuget.config")]
    [InlineData("artifacts/sy11a-test/x.globalconfig")]
    [InlineData("artifacts/sy11a-test/x.sln")]
    [InlineData("artifacts/sy11a-test/x.slnx")]
    [InlineData("artifacts/sy11a-test/run/X.cs")]
    [InlineData("artifacts/sy11a-test/run/X.csproj")]
    [InlineData("artifacts/sy11a-test/run/X.props")]
    [InlineData("artifacts/sy11a-test/run/X.targets")]
    [InlineData("artifacts/sy11a-test/run/X.CS")]
    public async Task OwnArtifactsTool_AnUntrackedBuildInputUnderItsOwnRootStillCountsAsync(string path)
    {
        Write(path, "<Project />");
        Write("artifacts/sy11a-test/check.sarif", "{}");

        ChangeSet changes = await GitChanges.GetAsync(_root, baseRef: null, "sy11a-test", TestContext.Current.CancellationToken);

        Assert.Equal([path], changes.ChangedFiles);
        Assert.False(EmptyChangeSet.Holds(changes));
    }

    // Plain run output under the tool's own root is still dropped.
    [Theory]
    [InlineData("artifacts/sy11a-test/run/Lib.Tests/coverage.cobertura.0a1b.xml")]
    [InlineData("artifacts/sy11a-test/check.sarif")]
    [InlineData("artifacts/sy11a-test/run/Lib.Tests/TestResults/results.trx")]
    [InlineData("artifacts/sy11a-test/mutate.json")]
    public async Task OwnArtifactsTool_PlainRunOutputIsStillDroppedAsync(string path)
    {
        Write(path, "output");

        ChangeSet changes = await GitChanges.GetAsync(_root, baseRef: null, "sy11a-test", TestContext.Current.CancellationToken);

        Assert.Empty(changes.ChangedFiles);
    }

    // The prefix is ordinal: a root spelled in another case is another folder (on a case-sensitive file system) and counts.
    [Theory]
    [InlineData("Artifacts/sy11a-test/x.txt")]
    [InlineData("artifacts/SY11A-test/x.txt")]
    public async Task OwnArtifactsTool_ARootSpelledInAnotherCaseStillCountsAsync(string path)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the two spellings are one folder on a case-insensitive file system");
        Write(path, "x");

        ChangeSet changes = await GitChanges.GetAsync(_root, baseRef: null, "sy11a-test", TestContext.Current.CancellationToken);

        Assert.Equal([path], changes.ChangedFiles);
    }

    // A tracked file deleted under the tool's own root is a change of the repository's own file: it counts.
    [Fact]
    public async Task OwnArtifactsTool_ATrackedDeletionUnderItsOwnRootStillCountsAsync()
    {
        Write("artifacts/sy11a-test/baseline.json", "{}");
        _ = await Git.RunAsync(_root, "add", "-A");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "tracked artifact");
        _ = await Git.RunAsync(_root, "update-ref", "refs/remotes/origin/master", "HEAD");
        File.Delete(Path.Combine(_root, "artifacts", "sy11a-test", "baseline.json"));

        ChangeSet changes = await GitChanges.GetAsync(_root, baseRef: null, "sy11a-test", TestContext.Current.CancellationToken);

        Assert.Equal(["artifacts/sy11a-test/baseline.json"], changes.ChangedFiles);
    }

    private void Write(string relativePath, string content)
    {
        string full = Path.Combine(_root, relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }
}
