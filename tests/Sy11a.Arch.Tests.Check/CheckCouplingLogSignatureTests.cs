using Sy11a.Arch.Cli;
using Sy11a.Gate.ProcessTests;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The coupling log of the arch gate (#893 sweep row 16): a repository whose config says <c>log.showSignature=true</c> with a
/// <c>gpg.program</c> and a <c>gpg.ssh.program</c> of its own, and whose history holds a forged PGP and a forged SSH
/// <c>gpgsig</c>, runs neither verifier through the gate's log. The control shows the plain git runs both. Real git, no
/// network; Unix only. The current directory is process wide and git is resolved against it, so the class shares its
/// collection.
/// </summary>
[Collection(CurrentDirectoryCollection.Name)]
public sealed class CheckCouplingLogSignatureTests : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("sy11a-arch-signed-").FullName;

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

    private async Task<(string Repository, string Head, string GpgMarker, string SshMarker)> CreateAsync()
    {
        (string repository, string commit) = await HostileRepository.CreateCommittedAsync(_base, "signed", Token);
        string pgp = await HostileRepository.WriteSignedCommitAsync(repository, commit, commit, ssh: false, "pgp-signed", Token);
        string head = await HostileRepository.WriteSignedCommitAsync(repository, commit, pgp, ssh: true, "ssh-signed", Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "update-ref", "refs/heads/main", head);
        (string gpg, string gpgMarker) = await HostileRepository.MarkerScriptAsync(_base, "gpg", Token);
        (string ssh, string sshMarker) = await HostileRepository.MarkerScriptAsync(_base, "gpg-ssh", Token);
        await HostileRepository.ArmSignatureVerifiersAsync(repository, gpg, ssh, Token);
        return (repository, head, gpgMarker, sshMarker);
    }

    [Fact]
    public async Task Control_APlainCouplingLogRunsBothVerifiersAsync()
    {
        (string repository, _, string gpgMarker, string sshMarker) = await CreateAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["log", "--no-renames", "--numstat", "--format=commit:%H"], Token);

        Assert.True(File.Exists(gpgMarker) && File.Exists(sshMarker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task FetchAsyncRunsNeitherVerifierAndListsEveryCommitAsync()
    {
        (string repository, string head, string gpgMarker, string sshMarker) = await CreateAsync();

        string log = await CheckCouplingLog.FetchAsync(repository, Token);

        Assert.Contains("commit:" + head, log, StringComparison.Ordinal);
        Assert.Equal(3, log.Split('\n').Count(line => line.StartsWith("commit:", StringComparison.Ordinal)));
        Assert.False(File.Exists(gpgMarker), "the coupling log ran gpg.program");
        Assert.False(File.Exists(sshMarker), "the coupling log ran gpg.ssh.program");
    }
}
