using Sy11a.Docs.Repository;
using Sy11a.Gate.ProcessTests;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The docs gate's git client with no usable git (#794): no absolute <c>PATH</c> entry outside the repository holds git, so a
/// call fails as a <see cref="GitCliException"/> of a git that never ran, and a git planted in the repository is not run. The
/// <c>PATH</c> is process wide and is put back.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitCliGitNotFoundTests : IDisposable
{
    private readonly string? _path = Environment.GetEnvironmentVariable("PATH");

    private readonly string _base = Directory.CreateTempSubdirectory("sy11a-docs-gitcli-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PATH", _path);
        PlantedGit.RemoveQuietly(_base);
    }

    [Fact]
    public async Task WithNoGitOnThePath_ACallThrowsAGitCliExceptionOfAGitThatNeverRanAsync()
    {
        string repository = PlantedGit.CreateRepository(_base);
        Environment.SetEnvironmentVariable("PATH", PlantedGit.CreateEmptyBin(_base));

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(
            async () => await new GitCli(repository).RunAsync(["rev-parse", "--show-toplevel"], Token));

        Assert.Null(exception.ExitCode);
        Assert.Equal(["rev-parse", "--show-toplevel"], exception.Arguments, StringComparer.Ordinal);
        Assert.Contains("git was not found on an absolute PATH entry outside the repository", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithOnlyAGitInTheRepositoryOnThePath_TheGitIsNotRunAsync()
    {
        (string repository, string bin, string marker) = await PlantedGit.PlantInRepositoryAsync(_base, Token);
        Environment.SetEnvironmentVariable("PATH", bin);

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(
            async () => await new GitCli(repository).RunBytesAsync(["rev-parse", "HEAD"], Token));

        Assert.Null(exception.ExitCode);
        Assert.False(File.Exists(marker), "the git planted in the repository ran");
    }
}
