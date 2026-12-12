using Sy11a.Gate.Affected;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// A hostile partial clone cannot make a gate's git fetch a missing object (#893). Each fixture is shown hostile first: the
/// plain git of the control does run the promisor's command, or does fetch. Then the gate's reads (<see cref="GitChanges"/>)
/// fail or answer without that ever happening, and so does a git with <c>GitEnvironment.Apply</c> applied but
/// <c>GIT_NO_LAZY_FETCH</c> taken out again: the protocol layers hold on their own. Real git, no network; Unix only, the
/// planted commands are shell scripts.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitLazyFetchAttackTests : IDisposable
{
    private readonly ProcessStateScope _state = new("GIT_ALLOW_PROTOCOL", "GIT_PROTOCOL_FROM_USER", "GIT_NO_LAZY_FETCH");

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-lazyfetch-").FullName);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    // ssh promisor, core.sshCommand leaves a marker.

    [Fact]
    public async Task Control_APlainCatFileRunsTheSshCommandAsync()
    {
        (string repository, string blob, string marker) = await HostileRepository.CreateSshPromisorAsync(_base, Token);

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["cat-file", "blob", blob], Token);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task Control_APlainLsTreeWithSizesRunsTheSshCommandAsync()
    {
        (string repository, _, string marker) = await HostileRepository.CreateSshPromisorAsync(_base, Token);

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["ls-tree", "-l", "HEAD"], Token);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task ReadAtFailsAndTheSshCommandNeverRunsAsync()
    {
        (string repository, _, string marker) = await HostileRepository.CreateSshPromisorAsync(_base, Token);

        _ = await Assert.ThrowsAsync<AffectedException>(async () => await GitChanges.ReadAtAsync(repository, "HEAD", "f.txt", Token));

        Assert.False(File.Exists(marker), "the gate's read ran the promisor's ssh command");
    }

    [Fact]
    public async Task ListFilesAtAnswersAndTheSshCommandNeverRunsAsync()
    {
        (string repository, _, string marker) = await HostileRepository.CreateSshPromisorAsync(_base, Token);

        IReadOnlyList<string> files = await GitChanges.ListFilesAtAsync(repository, "HEAD", Token);

        Assert.Equal(["f.txt"], files, StringComparer.Ordinal);
        Assert.False(File.Exists(marker), "the gate's listing ran the promisor's ssh command");
    }

    [Fact]
    public async Task RunGitCatFileFailsAndTheSshCommandNeverRunsAsync()
    {
        (string repository, string blob, string marker) = await HostileRepository.CreateSshPromisorAsync(_base, Token);

        _ = await Assert.ThrowsAsync<AffectedException>(async () => await GitChanges.RunGitAsync(repository, ["cat-file", "blob", blob], hint: string.Empty, tempIndex: null, Token));

        Assert.False(File.Exists(marker), "the gate's cat-file ran the promisor's ssh command");
    }

    [Fact]
    public async Task RunGitLsTreeWithSizesNeverRunsTheSshCommandAsync()
    {
        (string repository, _, string marker) = await HostileRepository.CreateSshPromisorAsync(_base, Token);

        try
        {
            _ = await GitChanges.RunGitAsync(repository, ["ls-tree", "-l", "HEAD"], hint: string.Empty, tempIndex: null, Token);
        }
        catch (AffectedException)
        {
            // Failing is an answer too; only the fetch is not.
        }

        Assert.False(File.Exists(marker), "the gate's ls-tree -l ran the promisor's ssh command");
    }

    [Fact]
    public async Task ProtocolAllowNeverAloneBlocksWhenTheConfigAllowsNoProtocolAsync()
    {
        // No GIT_NO_LAZY_FETCH, no GIT_ALLOW_PROTOCOL: only the -c pair, against a config without protocol.<name>.allow.
        (string repository, string blob, string marker) = await HostileRepository.CreateSshPromisorAsync(_base, Token);

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["-c", "protocol.allow=never", "cat-file", "blob", blob], Token);

        Assert.True(run.ExitCode is not 0, run.Describe());
        Assert.False(File.Exists(marker), "protocol.allow=never did not stop the lazy fetch: " + run.Describe());
    }

    [Fact]
    public async Task Control_ProtocolAllowNeverAloneDoesNotHoldAgainstAProtocolSshAllowConfigAsync()
    {
        // The reason for GIT_ALLOW_PROTOCOL: protocol.ssh.allow=always in the repository config overrides the default policy.
        (string repository, string blob, string marker) = await HostileRepository.CreateSshPromisorAsync(_base, Token, allowSsh: true);

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["-c", "protocol.allow=never", "cat-file", "blob", blob], Token);

        Assert.True(File.Exists(marker), "protocol.ssh.allow=always no longer overrides protocol.allow=never: " + run.Describe());
    }

    [Fact]
    public async Task AgainstAProtocolSshAllowConfig_TheGatesReadsNeverRunTheSshCommandAsync()
    {
        (string repository, string blob, string marker) = await HostileRepository.CreateSshPromisorAsync(_base, Token, allowSsh: true);

        _ = await Assert.ThrowsAsync<AffectedException>(async () => await GitChanges.ReadAtAsync(repository, "HEAD", "f.txt", Token));
        _ = await Assert.ThrowsAsync<AffectedException>(async () => await GitChanges.RunGitAsync(repository, ["cat-file", "blob", blob], hint: string.Empty, tempIndex: null, Token));

        Assert.False(File.Exists(marker), "the gate's read ran the promisor's ssh command");
    }

    [Fact]
    public async Task AgainstAProtocolSshAllowConfig_ApplyWithoutNoLazyFetchStillBlocksAsync()
    {
        (string repository, string blob, string marker) = await HostileRepository.CreateSshPromisorAsync(_base, Token, allowSsh: true);

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["cat-file", "blob", blob], Token, start => HostileRepository.ApplyWithoutNoLazyFetch(start));

        Assert.True(run.ExitCode is not 0, run.Describe());
        Assert.False(File.Exists(marker), "the protocol layers alone did not stop the lazy fetch: " + run.Describe());
    }

    // (a) a real file:// partial clone, protocol.file.allow=always in its config.

    [Fact]
    public async Task Control_AFileCloneWithProtocolFileAllowFetchesPastProtocolAllowNeverAsync()
    {
        (string clone, string blob) = await HostileRepository.CreateFilePartialCloneAsync(_base, Token);

        FixtureGitRun run = await HostileRepository.RunAsync(clone, ["-c", "protocol.allow=never", "cat-file", "-p", blob], Token);

        Assert.True(run.ExitCode is 0, "the fixture is not hostile: " + run.Describe());
        Assert.Equal(HostileRepository.HiddenContent, run.Output);
    }

    [Fact]
    public async Task AFileClone_TheGatesReadsFailWithoutTheContentAsync()
    {
        (string clone, string blob) = await HostileRepository.CreateFilePartialCloneAsync(_base, Token);

        AffectedException read = await Assert.ThrowsAsync<AffectedException>(async () => await GitChanges.ReadAtAsync(clone, "HEAD", "f.txt", Token));
        AffectedException catFile = await Assert.ThrowsAsync<AffectedException>(async () => await GitChanges.RunGitAsync(clone, ["cat-file", "-p", blob], hint: string.Empty, tempIndex: null, Token));

        Assert.DoesNotContain(HostileRepository.HiddenContent.Trim(), read.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(HostileRepository.HiddenContent.Trim(), catFile.Message, StringComparison.Ordinal);
        Assert.False(await HostileRepository.HasObjectAsync(clone, blob, Token), "the gate's read fetched the blob");
    }

    [Fact]
    public async Task AFileClone_ApplyWithoutNoLazyFetchStillFailsAsync()
    {
        (string clone, string blob) = await HostileRepository.CreateFilePartialCloneAsync(_base, Token);

        FixtureGitRun run = await HostileRepository.RunAsync(clone, ["cat-file", "-p", blob], Token, start => HostileRepository.ApplyWithoutNoLazyFetch(start));

        Assert.True(run.ExitCode is not 0, run.Describe());
        Assert.DoesNotContain(HostileRepository.HiddenContent.Trim(), run.Output, StringComparison.Ordinal);
        Assert.False(await HostileRepository.HasObjectAsync(clone, blob, Token), "the protocol layers alone did not stop the fetch");
    }

    // (b) an ext:: promisor remote, protocol.ext.allow=always in the config.

    [Fact]
    public async Task Control_APlainCatFileRunsTheExtCommandAsync()
    {
        (string repository, string blob, string marker) = await HostileRepository.CreateExtPromisorAsync(_base, Token);

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["cat-file", "-p", blob], Token);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task AnExtRemote_TheGatesReadsNeverRunTheCommandAsync()
    {
        (string repository, string blob, string marker) = await HostileRepository.CreateExtPromisorAsync(_base, Token);

        _ = await Assert.ThrowsAsync<AffectedException>(async () => await GitChanges.ReadAtAsync(repository, "HEAD", "f.txt", Token));
        _ = await Assert.ThrowsAsync<AffectedException>(async () => await GitChanges.RunGitAsync(repository, ["cat-file", "-p", blob], hint: string.Empty, tempIndex: null, Token));

        Assert.False(File.Exists(marker), "the gate's read ran the ext:: command");
    }

    [Fact]
    public async Task AnExtRemote_ApplyWithoutNoLazyFetchStillBlocksAsync()
    {
        (string repository, string blob, string marker) = await HostileRepository.CreateExtPromisorAsync(_base, Token);

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["cat-file", "-p", blob], Token, start => HostileRepository.ApplyWithoutNoLazyFetch(start));

        Assert.True(run.ExitCode is not 0, run.Describe());
        Assert.False(File.Exists(marker), "the protocol layers alone did not stop the ext:: command: " + run.Describe());
    }

    // (c) the parent environment allows file and ext, and says the transport is the user's.

    [Fact]
    public async Task Control_AnInheritedWideProtocolListLetsPlainGitRunTheExtCommandAsync()
    {
        (string repository, string blob, string marker) = await HostileRepository.CreateExtPromisorAsync(_base, Token);

        FixtureGitRun run = await HostileRepository.RunAsync(
            repository,
            ["-c", "protocol.allow=never", "cat-file", "-p", blob],
            Token,
            start => HostileRepository.InheritWideProtocols(start));

        Assert.True(File.Exists(marker), "the inherited list does not widen plain git: " + run.Describe());
    }

    [Fact]
    public async Task AnInheritedWideProtocolList_ApplyStillRefusesTheExtRemoteAsync()
    {
        (string repository, string blob, string marker) = await HostileRepository.CreateExtPromisorAsync(_base, Token);

        FixtureGitRun run = await HostileRepository.RunAsync(
            repository,
            ["cat-file", "-p", blob],
            Token,
            start =>
            {
                HostileRepository.InheritWideProtocols(start);
                HostileRepository.ApplyWithoutNoLazyFetch(start);
            });

        Assert.True(run.ExitCode is not 0, run.Describe());
        Assert.False(File.Exists(marker), "an inherited GIT_ALLOW_PROTOCOL survived Apply: " + run.Describe());
    }

    [Fact]
    public async Task AnInheritedWideProtocolList_ApplyStillRefusesTheFileCloneAsync()
    {
        (string clone, string blob) = await HostileRepository.CreateFilePartialCloneAsync(_base, Token);

        FixtureGitRun run = await HostileRepository.RunAsync(
            clone,
            ["cat-file", "-p", blob],
            Token,
            start =>
            {
                HostileRepository.InheritWideProtocols(start);
                HostileRepository.ApplyWithoutNoLazyFetch(start);
            });

        Assert.True(run.ExitCode is not 0, run.Describe());
        Assert.False(await HostileRepository.HasObjectAsync(clone, blob, Token), "an inherited GIT_ALLOW_PROTOCOL survived Apply");
    }

    [Fact]
    public async Task AnInheritedWideProtocolListInTheProcess_TheGatesReadsStillRefuseBothAsync()
    {
        (string extRepository, string extBlob, string marker) = await HostileRepository.CreateExtPromisorAsync(_base, Token);
        (string clone, string fileBlob) = await HostileRepository.CreateFilePartialCloneAsync(_base, Token);
        Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", "file:ext");
        Environment.SetEnvironmentVariable("GIT_PROTOCOL_FROM_USER", "1");
        Environment.SetEnvironmentVariable("GIT_NO_LAZY_FETCH", "0");

        _ = await Assert.ThrowsAsync<AffectedException>(async () => await GitChanges.ReadAtAsync(extRepository, "HEAD", "f.txt", Token));
        _ = await Assert.ThrowsAsync<AffectedException>(async () => await GitChanges.RunGitAsync(clone, ["cat-file", "-p", fileBlob], hint: string.Empty, tempIndex: null, Token));
        _ = await Assert.ThrowsAsync<AffectedException>(async () => await GitChanges.RunGitAsync(extRepository, ["cat-file", "-p", extBlob], hint: string.Empty, tempIndex: null, Token));

        Assert.False(File.Exists(marker), "the gate's read ran the ext:: command");
        Assert.False(await HostileRepository.HasObjectAsync(clone, fileBlob, Token), "the gate's read fetched the blob");
    }
}
