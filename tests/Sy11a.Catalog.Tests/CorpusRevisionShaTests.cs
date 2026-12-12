using System.Diagnostics;
using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.Tests;

public sealed class CorpusRevisionShaTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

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

    private async Task<string> CreateRepositoryWithOneCommitAsync(CancellationToken cancellationToken)
    {
        _ = await GitAsync(_temp.Path, cancellationToken, "init", "-q");
        _ = await GitAsync(_temp.Path, cancellationToken, "-c", "user.name=sha-test", "-c", "user.email=sha-test@example.invalid", "commit", "-q", "--allow-empty", "-m", "one");
        return await GitAsync(_temp.Path, cancellationToken, "rev-parse", "HEAD");
    }

    [Fact]
    public async Task ResolveAt_CommitSha_ResolvesToTheFortyHexShaAsync()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string sha = await CreateRepositoryWithOneCommitAsync(cancellationToken);

        RevisionResult result = await CorpusRevision.RevParseCommitAsync(_temp.Path, fetchRepository: false, sha, $"ref '{sha}' does not resolve to a commit", cancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Equal(sha, result.Sha);
        Assert.Equal(40, result.Sha!.Length);
    }

    [Fact]
    public async Task ResolveAt_Head_ResolvesToTheCommitShaAsync()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string sha = await CreateRepositoryWithOneCommitAsync(cancellationToken);

        RevisionResult result = await CorpusRevision.RevParseCommitAsync(_temp.Path, fetchRepository: false, "HEAD", "ref 'HEAD' does not resolve to a commit", cancellationToken);

        Assert.Equal(sha, result.Sha);
    }

    [Fact]
    public async Task ResolveAt_UnknownRef_IsRefNotFoundAsync()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        _ = await CreateRepositoryWithOneCommitAsync(cancellationToken);

        RevisionResult result = await CorpusRevision.RevParseCommitAsync(_temp.Path, fetchRepository: false, "no-such-ref", "ref 'no-such-ref' does not resolve to a commit", cancellationToken);

        Assert.False(result.IsSuccess);
        Assert.Equal("ref-not-found", result.FailureStatus);
    }
}
