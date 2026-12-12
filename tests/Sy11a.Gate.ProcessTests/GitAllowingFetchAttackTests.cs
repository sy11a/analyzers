using System.Diagnostics;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The one git that fetches on purpose (#893, the corpus fetch) cannot be widened by the repository it fetches into:
/// <see cref="GitEnvironment.ApplyAllowingFetch"/> allows https alone, so a remote that is an <c>ext::</c> command or a
/// <c>file://</c> path is refused although the repository config says <c>protocol.&lt;name&gt;.allow=always</c>, and an
/// inherited <c>GIT_ALLOW_PROTOCOL</c> does not widen it either. Each control shows the plain git does fetch. Real git, no
/// network.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitAllowingFetchAttackTests : IDisposable
{
    private readonly ProcessStateScope _state = new();

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-allowfetch-").FullName);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    private static void InheritWideThenAllowFetch(ProcessStartInfo startInfo)
    {
        HostileRepository.InheritWideProtocols(startInfo);
        GitEnvironment.ApplyAllowingFetch(startInfo, startInfo.WorkingDirectory);
    }

    // A repository whose origin is an ext:: command that leaves the marker, with protocol.ext.allow=always.
    private async Task<(string Repository, string Marker)> CreateExtRemoteAsync()
    {
        (string repository, _) = await HostileRepository.CreateMissingBlobAsync(_base, "ext-remote", Token);
        string marker = Path.Combine(_base, "ext-fetch-ran");
        _ = await HostileRepository.SetUpAsync(repository, Token, "remote", "add", "origin", HostileRepository.ExtUrl(marker));
        _ = await HostileRepository.SetUpAsync(repository, Token, "config", "protocol.ext.allow", "always");
        return (repository, marker);
    }

    // A repository whose origin is a file:// source, with protocol.file.allow=always.
    private async Task<(string Repository, string Commit)> CreateFileRemoteAsync()
    {
        (string source, string commit, _) = await HostileRepository.CreateSourceAsync(_base, Token);
        string repository = Path.Combine(_base, "fetcher");
        _ = Directory.CreateDirectory(repository);
        _ = await HostileRepository.SetUpAsync(repository, Token, "init", "--quiet", "--initial-branch=main");
        _ = await HostileRepository.SetUpAsync(repository, Token, "remote", "add", "origin", "file://" + source);
        _ = await HostileRepository.SetUpAsync(repository, Token, "config", "protocol.file.allow", "always");
        return (repository, commit);
    }

    [Fact]
    public async Task Control_APlainFetchRunsTheExtCommandAsync()
    {
        (string repository, string marker) = await CreateExtRemoteAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["fetch", "origin"], Token);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task AFetchThroughTheOptOutRefusesTheExtRemoteAsync()
    {
        (string repository, string marker) = await CreateExtRemoteAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["fetch", "origin"], Token, start => GitEnvironment.ApplyAllowingFetch(start, start.WorkingDirectory));

        Assert.True(run.ExitCode is not 0, run.Describe());
        Assert.False(File.Exists(marker), "the opt-out fetch ran the ext:: command: " + run.Describe());
    }

    [Fact]
    public async Task AnInheritedWideProtocolList_AFetchThroughTheOptOutStillRefusesTheExtRemoteAsync()
    {
        (string repository, string marker) = await CreateExtRemoteAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["fetch", "origin"], Token, start => InheritWideThenAllowFetch(start));

        Assert.True(run.ExitCode is not 0, run.Describe());
        Assert.False(File.Exists(marker), "an inherited GIT_ALLOW_PROTOCOL widened the opt-out fetch: " + run.Describe());
    }

    [Fact]
    public async Task Control_APlainFetchTakesTheFileRemoteAsync()
    {
        (string repository, string commit) = await CreateFileRemoteAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["fetch", "origin"], Token);

        Assert.True(run.ExitCode is 0, "the fixture is not hostile: " + run.Describe());
        Assert.True(await HostileRepository.HasObjectAsync(repository, commit, Token), "the plain fetch brought no objects");
    }

    [Fact]
    public async Task AFetchThroughTheOptOutRefusesTheFileRemoteAsync()
    {
        (string repository, string commit) = await CreateFileRemoteAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["fetch", "origin"], Token, start => GitEnvironment.ApplyAllowingFetch(start, start.WorkingDirectory));

        Assert.True(run.ExitCode is not 0, run.Describe());
        Assert.False(await HostileRepository.HasObjectAsync(repository, commit, Token), "the opt-out fetch brought the file remote's objects");
    }

    [Fact]
    public async Task AnInheritedWideProtocolList_AFetchThroughTheOptOutStillRefusesTheFileRemoteAsync()
    {
        (string repository, string commit) = await CreateFileRemoteAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["fetch", "origin"], Token, start => InheritWideThenAllowFetch(start));

        Assert.True(run.ExitCode is not 0, run.Describe());
        Assert.False(await HostileRepository.HasObjectAsync(repository, commit, Token), "an inherited GIT_ALLOW_PROTOCOL widened the opt-out fetch");
    }
}
