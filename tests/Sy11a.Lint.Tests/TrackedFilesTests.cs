using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

public sealed class TrackedFilesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-tracked-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task EmptyGitDirectory_IsAGitProblemNamingTheRootAsync()
    {
        _ = Directory.CreateDirectory(Path.Combine(_root, ".git"));

        TrackedFiles tracked = await TrackedFiles.LoadAsync(_root, TestContext.Current.CancellationToken);

        Assert.False(tracked.GitAvailable);
        Assert.NotNull(tracked.GitProblem);
        Assert.Equal("SY-GIT", tracked.GitProblem.Id);
        Assert.Contains(_root, tracked.GitProblem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GitFile_IsAGitProblemNamingTheRootAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, ".git"), "gitdir: does-not-exist", TestContext.Current.CancellationToken);

        TrackedFiles tracked = await TrackedFiles.LoadAsync(_root, TestContext.Current.CancellationToken);

        Assert.False(tracked.GitAvailable);
        Assert.NotNull(tracked.GitProblem);
        Assert.Equal("SY-GIT", tracked.GitProblem.Id);
        Assert.Contains(_root, tracked.GitProblem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoGitInTheRootNorAnyAncestor_IsUnavailableWithoutAProblemAsync()
    {
        for (DirectoryInfo? ancestor = Directory.GetParent(_root); ancestor is not null; ancestor = ancestor.Parent)
        {
            string g = Path.Combine(ancestor.FullName, ".git");
            Assert.False(Directory.Exists(g) || File.Exists(g), $"temp root {_root} is inside a git work tree ({g}); set TMPDIR outside any repository");
        }

        TrackedFiles tracked = await TrackedFiles.LoadAsync(_root, TestContext.Current.CancellationToken);

        Assert.False(tracked.GitAvailable);
        Assert.Null(tracked.GitProblem);
    }

    [Fact]
    public async Task RootWithoutGitWhoseAncestorHasOne_IsAGitProblemAsync()
    {
        await Git.InitAsync(_root);
        string sub = Path.Combine(_root, "a", "b");
        _ = Directory.CreateDirectory(sub);

        TrackedFiles tracked = await TrackedFiles.LoadAsync(sub, TestContext.Current.CancellationToken);

        Assert.False(tracked.GitAvailable);
        Assert.NotNull(tracked.GitProblem);
        Assert.Equal("SY-GIT", tracked.GitProblem.Id);
        Assert.Contains(sub, tracked.GitProblem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RootWithoutGitWhoseAncestorHasAGitFile_IsAGitProblemAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, ".git"), "gitdir: does-not-exist", TestContext.Current.CancellationToken);
        string sub = Path.Combine(_root, "sub");
        _ = Directory.CreateDirectory(sub);

        TrackedFiles tracked = await TrackedFiles.LoadAsync(sub, TestContext.Current.CancellationToken);

        Assert.False(tracked.GitAvailable);
        Assert.NotNull(tracked.GitProblem);
        Assert.Equal("SY-GIT", tracked.GitProblem.Id);
        Assert.Contains(sub, tracked.GitProblem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RealRepository_ListsTheTrackedFilesWithoutAProblemAsync()
    {
        await Git.InitAsync(_root);
        string file = await StagedFileAsync("A.cs");
        string other = Path.Combine(_root, "B.cs");
        await File.WriteAllTextAsync(other, "class B { }", TestContext.Current.CancellationToken);

        TrackedFiles tracked = await TrackedFiles.LoadAsync(_root, TestContext.Current.CancellationToken);

        Assert.True(tracked.GitAvailable);
        Assert.Null(tracked.GitProblem);
        Assert.True(tracked.IsTracked(file));
        Assert.False(tracked.IsTracked(other));
    }

    // Opus batch 92985711 minor 4: the tracked listing matches a path by the repository's own case rule (git's
    // core.ignorecase), not the running OS's: only `true` makes `A.props` the tracked `a.props`; `false` and an unset
    // key keep them two paths.
    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData(null, false)]
    public async Task ACaseVariantOfATrackedFile_IsTracked_OnlyWhereTheRepositoryIgnoresCaseAsync(string? ignoreCase, bool tracked)
    {
        await Git.InitAsync(_root);
        if (ignoreCase is not null)
        {
            _ = await Git.RunAsync(_root, "config", "core.ignorecase", ignoreCase);
        }

        string staged = await StagedFileAsync("a.props");

        TrackedFiles files = await TrackedFiles.LoadAsync(_root, TestContext.Current.CancellationToken);

        Assert.Equal((true, true, tracked), (files.GitAvailable, files.IsTracked(staged), files.IsTracked(Path.Combine(_root, "A.props"))));
    }

    // A file written under the root and staged; its full path.
    private async Task<string> StagedFileAsync(string name)
    {
        string path = Path.Combine(_root, name);
        await File.WriteAllTextAsync(path, "class A { }", TestContext.Current.CancellationToken);
        _ = await Git.RunAsync(_root, "add", "--", name);
        return path;
    }

    [Fact]
    public async Task CallerCancellation_PropagatesAsync()
    {
        await Git.InitAsync(_root);
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await TrackedFiles.LoadAsync(_root, cancelled.Token));
    }
}
