using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// The catalog's git calls with no usable git (#794): no absolute <c>PATH</c> entry outside the corpus repository holds git.
/// Resolving a revision is then a failure to reach the repository (<c>fetch-failed</c>), with or without the fetch, and the
/// extraction ends with -1 and says why on stderr. The <c>PATH</c> and the console are process wide and are put back.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitNotFoundTests : IDisposable
{
    private const string NotFound = "git was not found on an absolute PATH entry outside the repository";

    private readonly string? _path = Environment.GetEnvironmentVariable("PATH");

    private readonly TempDirectory _temp = new();

    public GitNotFoundTests()
    {
        _ = Directory.CreateDirectory(Repository);
        _ = Directory.CreateDirectory(Path.Combine(Repository, ".git"));
        _ = Directory.CreateDirectory(_temp.Combine("empty-bin"));
        Environment.SetEnvironmentVariable("PATH", _temp.Combine("empty-bin"));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Repository => _temp.Combine("repo");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PATH", _path);
        _temp.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resolve_WithNoGit_IsFetchFailedAsync(bool noFetch)
    {
        // Pinned (#913), so the fetch gets as far as starting git.
        CorpusRepositoryEntry entry = CorpusEntryJson.Entry(Repository, "HEAD", "https://example.invalid/repo.git", new string('a', 40));

        RevisionResult result = await CorpusRevision.ResolveAsync(entry, noFetch, Token);

        Assert.False(result.IsSuccess);
        Assert.Equal("fetch-failed", result.FailureStatus);
        Assert.Contains(NotFound, result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolve_WithAGitTheGateRefuses_CarriesTheRefusalTextNotTheNotFoundTextAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in git is a shell script");
        string bin = Directory.CreateDirectory(_temp.Combine("user-bin")).FullName;
        string git = Path.Combine(bin, "git");
        string marker = _temp.Combine("started");
        await File.WriteAllTextAsync(git, "#!/bin/sh\n: > '" + marker + "'\nexit 0\n", Token);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(git, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Environment.SetEnvironmentVariable("PATH", bin);
        CorpusRepositoryEntry entry = CorpusEntryJson.Entry(Repository, "HEAD", "https://example.invalid/repo.git", new string('a', 40));

        RevisionResult result = await CorpusRevision.ResolveAsync(entry, noFetch: false, Token);

        Assert.Equal("fetch-failed", result.FailureStatus);
        Assert.Contains("could not start git: ", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(NotFound, result.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(marker), "the refused git was started");
    }

    [Fact]
    public async Task ResolveAt_WithNoGit_IsFetchFailedAsync()
    {
        RevisionResult result = await CorpusRevision.RevParseCommitAsync(Repository, fetchRepository: false, "HEAD", "ref 'HEAD' does not resolve to a commit", Token);

        Assert.Equal("fetch-failed", result.FailureStatus);
        Assert.Contains(NotFound, result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExtractRepo_WithNoGit_ExitsMinusOneAndSaysWhyOnStderrAsync()
    {
        CorpusRepositoryEntry entry = new(Name: "repo", Path: Repository);
        string copyRoot = _temp.Combine("copy");
        _ = Directory.CreateDirectory(copyRoot);
        TextWriter previous = Console.Error;
        await using StringWriter error = new();
        int exitCode;
        Console.SetError(error);
        try
        {
            exitCode = await RepositoryExtractor.ExtractRepoAsync(entry, new string('0', 40), copyRoot, gitDirectory: null, Token);
        }
        finally
        {
            Console.SetError(previous);
        }

        Assert.Equal(-1, exitCode);
        Assert.Contains("git archive failed: " + NotFound, error.ToString(), StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(copyRoot));
    }
}
