using Sy11a.Gate.ProcessTests;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.Tests;

/// <summary>
/// The commit read of the git gate (#893 sweep row 17): a repository whose config says <c>log.showSignature=true</c> with a
/// <c>gpg.program</c> and a <c>gpg.ssh.program</c> of its own, and whose commits carry a forged PGP and a forged SSH
/// <c>gpgsig</c>, runs neither verifier through <see cref="GitCliReader.CommitsAsync"/>, and the commits read as they are.
/// The control shows the plain git runs both. Real git, no network; Unix only.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class GitCliReaderSignatureTests : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("sy11a-git-signed-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_base, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private async Task<(string Repository, string Base, string Pgp, string Head, string GpgMarker, string SshMarker)> CreateAsync()
    {
        (string repository, string commit) = await HostileRepository.CreateCommittedAsync(_base, "signed", Token);
        string pgp = await HostileRepository.WriteSignedCommitAsync(repository, commit, commit, ssh: false, "pgp-signed", Token);
        string head = await HostileRepository.WriteSignedCommitAsync(repository, commit, pgp, ssh: true, "ssh-signed", Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "update-ref", "refs/heads/main", head);
        (string gpg, string gpgMarker) = await HostileRepository.MarkerScriptAsync(_base, "gpg", Token);
        (string ssh, string sshMarker) = await HostileRepository.MarkerScriptAsync(_base, "gpg-ssh", Token);
        await HostileRepository.ArmSignatureVerifiersAsync(repository, gpg, ssh, Token);
        return (repository, commit, pgp, head, gpgMarker, sshMarker);
    }

    [Fact]
    public async Task Control_APlainCommitLogRunsBothVerifiersAsync()
    {
        (string repository, string baseSha, _, string head, string gpgMarker, string sshMarker) = await CreateAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(
            repository,
            ["log", "--format=%H%x00%P%x00%B%x1e", "--reverse", baseSha + ".." + head],
            Token);

        Assert.True(File.Exists(gpgMarker) && File.Exists(sshMarker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task CommitsAsyncRunsNeitherVerifierAndReadsTheCommitsAsync()
    {
        (string repository, string baseSha, string pgp, string head, string gpgMarker, string sshMarker) = await CreateAsync();

        IReadOnlyList<GitCommit> commits = await new GitCliReader(repository).CommitsAsync(baseSha, head, Token);

        Assert.Equal([pgp, head], commits.Select(commit => commit.Sha), StringComparer.Ordinal);
        Assert.False(File.Exists(gpgMarker), "the commit read ran gpg.program");
        Assert.False(File.Exists(sshMarker), "the commit read ran gpg.ssh.program");
    }
}
