using System.Diagnostics;
using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// A corpus entry may name a relative path (#1246): the revision resolves against the current directory of the audit,
/// and git must not be asked to change into the relative directory twice. The current directory is process wide.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class CorpusRevisionRelativePathTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    private readonly string _previousDirectory = Environment.CurrentDirectory;

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_previousDirectory);
        _temp.Dispose();
    }

    private static async Task<string> GitAsync(string repository, CancellationToken cancellationToken, params string[] arguments)
    {
        ProcessStartInfo startInfo = new("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("-C");
        startInfo.ArgumentList.Add(repository);
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = new() { StartInfo = startInfo };
        _ = process.Start();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        Assert.True(process.ExitCode is 0, $"git {string.Join(' ', arguments)}: {await stderr}");
        return (await stdout).Trim();
    }

    private async Task<(string Sha, string Relative)> CreateRepositoryBelowTheCurrentDirectoryAsync(CancellationToken cancellationToken)
    {
        string repository = Path.Combine(_temp.Path, "clone");
        _ = Directory.CreateDirectory(repository);
        _ = await GitAsync(repository, cancellationToken, "init", "-q");
        _ = await GitAsync(repository, cancellationToken, "-c", "user.name=rel-test", "-c", "user.email=rel-test@example.invalid", "commit", "-q", "--allow-empty", "-m", "one");
        string sha = await GitAsync(repository, cancellationToken, "rev-parse", "HEAD");
        Directory.SetCurrentDirectory(_temp.Path);
        return (sha, "clone");
    }

    [Fact]
    public async Task ResolveAt_ARelativeRepositoryPath_ResolvesTheRevisionAsync()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        (string sha, string relative) = await CreateRepositoryBelowTheCurrentDirectoryAsync(cancellationToken);

        RevisionResult result = await CorpusRevision.RevParseCommitAsync(
            CorpusRevision.AbsoluteCorpusPath(relative), fetchRepository: false, "HEAD", "ref does not resolve to a commit", cancellationToken);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(sha, result.Sha);
    }

    [Fact]
    public async Task Resolve_NoFetch_ARelativeEntryPath_ResolvesTheRefAsync()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        (string sha, string relative) = await CreateRepositoryBelowTheCurrentDirectoryAsync(cancellationToken);
        CorpusRepositoryEntry entry = new(Path: relative, Ref: "HEAD");

        RevisionResult result = await CorpusRevision.ResolveAsync(entry, noFetch: true, cancellationToken);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(sha, result.Sha);
    }
}
