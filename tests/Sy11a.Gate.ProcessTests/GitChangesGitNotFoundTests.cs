using Sy11a.Gate.Affected;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The affected-mode git calls with no usable git (#794): no absolute <c>PATH</c> entry outside the repository holds git, so
/// the call fails as an <see cref="AffectedException"/> that says so, and a git planted in the repository is never run.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitChangesGitNotFoundTests : IDisposable
{
    private const string NotFound = "could not start git: git was not found on an absolute PATH entry outside the repository";

    private readonly ProcessStateScope _state = new();

    private readonly string _base = Directory.CreateTempSubdirectory("sy11a-gitchanges-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    [Fact]
    public async Task WithNoGitOnThePath_RunGitThrowsTheNotFoundTextAsync()
    {
        string repository = PlantedGit.CreateRepository(_base);
        ProcessStateScope.SetPath(PlantedGit.CreateEmptyBin(_base));

        AffectedException exception = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.RunGitAsync(repository, ["rev-parse", "HEAD"], hint: string.Empty, tempIndex: null, Token));

        Assert.Equal("git rev-parse HEAD: " + NotFound, exception.Message);
    }

    [Fact]
    public async Task WithOnlyAGitInTheRepositoryOnThePath_RunGitThrowsTheNotFoundTextAsync()
    {
        (string repository, string bin, string marker) = await PlantedGit.PlantInRepositoryAsync(_base, Token);
        ProcessStateScope.SetPath(bin);

        AffectedException exception = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.RunGitAsync(repository, ["status"], hint: string.Empty, tempIndex: null, Token));

        Assert.Contains(NotFound, exception.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(marker), "the git planted in the repository ran");
    }
}
