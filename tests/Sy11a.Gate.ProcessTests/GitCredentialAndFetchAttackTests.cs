using System.Diagnostics;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The #893 sweep rows of the one git that fetches (<see cref="GitEnvironment.ApplyAllowingFetch"/>) and of the credential
/// path every gate git shares: a repository's <c>core.askPass</c> or <c>credential.helper</c>, an inherited
/// <c>SSH_ASKPASS</c>, a <c>reference-transaction</c> hook and a <c>core.alternateRefsCommand</c> run nothing through the
/// shared <c>-c</c> list. The credential rows ask git directly with <c>git credential fill</c> (no network); the fetch rows
/// fetch from a local <c>file://</c> remote, so the test re-allows the file transport after the opt-out (the https-only
/// list is pinned elsewhere): what is left to hold is the <c>-c</c> list alone. Each row has its plain-git control. Unix
/// only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitCredentialAndFetchAttackTests : IDisposable
{
    private const string CredentialRequest = "protocol=https\nhost=example.invalid\n\n";

    // The arguments of `git credential fill`, which reads CredentialRequest from stdin.
    private static readonly string[] _credentialFill = ["credential", "fill"];

    private readonly ProcessStateScope _state = new();

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-credfetch-").FullName);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    public static TheoryData<string> GateMethods => [nameof(GitEnvironment.Apply), nameof(GitEnvironment.ApplyAllowingFetch)];

    private static Action<ProcessStartInfo> Gate(string method, Action<ProcessStartInfo>? before = null)
    {
        return start =>
        {
            before?.Invoke(start);
            if (method is nameof(GitEnvironment.Apply))
            {
                GitEnvironment.Apply(start, start.WorkingDirectory);
            }
            else
            {
                GitEnvironment.ApplyAllowingFetch(start, start.WorkingDirectory);
            }
        };
    }

    // core.askPass in the repository config.

    private async Task<(string Repository, string Marker)> CreateAskPassAsync()
    {
        (string repository, _) = await HostileRepository.CreateCommittedAsync(_base, "askpass", Token);
        (string script, string marker) = await HostileRepository.MarkerScriptAsync(_base, "askpass", Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "config", "core.askPass", script);
        return (repository, marker);
    }

    [Fact]
    public async Task Control_APlainCredentialFillRunsTheConfiguredAskPassAsync()
    {
        (string repository, string marker) = await CreateAskPassAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(repository, _credentialFill, Token, configure: null, CredentialRequest);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Theory]
    [MemberData(nameof(GateMethods))]
    public async Task TheGatesGitNeverRunsTheConfiguredAskPassAsync(string method)
    {
        (string repository, string marker) = await CreateAskPassAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(repository, _credentialFill, Token, Gate(method), CredentialRequest);

        Assert.False(File.Exists(marker), "core.askPass ran: " + run.Describe());
    }

    // SSH_ASKPASS inherited from the parent.

    [Fact]
    public async Task Control_AnInheritedSshAskPassRunsInAPlainCredentialFillAsync()
    {
        (string repository, _) = await HostileRepository.CreateCommittedAsync(_base, "ssh-askpass", Token);
        (string script, string marker) = await HostileRepository.MarkerScriptAsync(_base, "ssh-askpass", Token);

        FixtureGitRun run = await HostileRepository.RunAsync(repository, _credentialFill, Token, start => start.Environment["SSH_ASKPASS"] = script, CredentialRequest);

        Assert.True(File.Exists(marker), "the inherited SSH_ASKPASS does not reach plain git: " + run.Describe());
    }

    [Theory]
    [MemberData(nameof(GateMethods))]
    public async Task AnInheritedSshAskPassNeverRunsThroughTheGatesGitAsync(string method)
    {
        (string repository, _) = await HostileRepository.CreateCommittedAsync(_base, "ssh-askpass", Token);
        (string script, string marker) = await HostileRepository.MarkerScriptAsync(_base, "ssh-askpass", Token);

        FixtureGitRun run = await HostileRepository.RunAsync(
            repository,
            _credentialFill,
            Token,
            Gate(method, start =>
            {
                start.Environment["SSH_ASKPASS"] = script;
                start.Environment["SSH_ASKPASS_REQUIRE"] = "force";
            }),
            CredentialRequest);

        Assert.False(File.Exists(marker), "SSH_ASKPASS ran: " + run.Describe());
    }

    // credential.helper in the repository config.

    private async Task<(string Repository, string Marker)> CreateCredentialHelperAsync()
    {
        (string repository, _) = await HostileRepository.CreateCommittedAsync(_base, "helper", Token);
        (string script, string marker) = await HostileRepository.MarkerScriptAsync(_base, "credential-helper", Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "config", "credential.helper", "!" + script);
        _ = await HostileRepository.SetUpAsync(repository, Token, "config", "credential.https://example.invalid.helper", "!" + script);
        return (repository, marker);
    }

    [Fact]
    public async Task Control_APlainCredentialFillRunsTheConfiguredHelperAsync()
    {
        (string repository, string marker) = await CreateCredentialHelperAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(repository, _credentialFill, Token, configure: null, CredentialRequest);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Theory]
    [MemberData(nameof(GateMethods))]
    public async Task TheGatesGitNeverRunsTheConfiguredHelperAsync(string method)
    {
        (string repository, string marker) = await CreateCredentialHelperAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(repository, _credentialFill, Token, Gate(method), CredentialRequest);

        Assert.False(File.Exists(marker), "credential.helper ran: " + run.Describe());
    }

    // A local fetch: a reference-transaction hook and a core.alternateRefsCommand with an alternate object store.

    private async Task<(string Repository, string Upstream, string[] Markers)> CreateFetcherAsync()
    {
        (string upstream, _) = await HostileRepository.CreateCommittedAsync(_base, "upstream", Token);
        (string alternate, _) = await HostileRepository.CreateCommittedAsync(_base, "alternate", Token);
        string repository = Path.Combine(_base, "fetcher");
        _ = Directory.CreateDirectory(repository);
        _ = await HostileRepository.SetUpAsync(repository, Token, "init", "--quiet", "--initial-branch=main");
        _ = await HostileRepository.SetUpAsync(repository, Token, "remote", "add", "origin", "file://" + upstream);

        (string hookScript, string hookMarker) = await HostileRepository.MarkerScriptAsync(_base, "reference-transaction", Token, exitCode: 0);
        string hook = Path.Combine(repository, ".git", "hooks", "reference-transaction");
        File.Copy(hookScript, hook, overwrite: true);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        (string alternateRefs, string alternateRefsMarker) = await HostileRepository.MarkerScriptAsync(_base, "alternate-refs", Token, exitCode: 0);
        await File.WriteAllTextAsync(
            Path.Combine(repository, ".git", "objects", "info", "alternates"),
            Path.Combine(alternate, ".git", "objects") + "\n",
            Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "config", "core.alternateRefsCommand", alternateRefs);
        return (repository, upstream, [hookMarker, alternateRefsMarker]);
    }

    private static readonly string[] _corpusFetch = ["fetch", "--quiet", "--all", "--prune", "--no-recurse-submodules"];

    [Fact]
    public async Task Control_APlainLocalFetchRunsTheHookAndTheAlternateRefsCommandAsync()
    {
        (string repository, _, string[] markers) = await CreateFetcherAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(repository, _corpusFetch, Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.All(markers, marker => Assert.True(File.Exists(marker), Path.GetFileName(marker) + " did not run: " + run.Describe()));
    }

    [Fact]
    public async Task ALocalFetchThroughTheOptOutRunsNeitherAndStillFetchesAsync()
    {
        (string repository, string upstream, string[] markers) = await CreateFetcherAsync();
        string head = await HostileRepository.SetUpAsync(upstream, Token, "rev-parse", "HEAD");

        FixtureGitRun run = await HostileRepository.RunAsync(
            repository,
            _corpusFetch,
            Token,
            start =>
            {
                GitEnvironment.ApplyAllowingFetch(start, start.WorkingDirectory);
                start.Environment["GIT_ALLOW_PROTOCOL"] = "file";
            });

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(head, await HostileRepository.SetUpAsync(repository, Token, "rev-parse", "refs/remotes/origin/main"));
        Assert.All(markers, marker => Assert.False(File.Exists(marker), Path.GetFileName(marker) + " ran: " + run.Describe()));
    }

    // A checkout that commits an executable bin/true, and a gate git started with that directory first on its PATH: git
    // looks a bare command name up on the PATH, so neither an askpass nor an alternate-refs command may be a bare name.

    private async Task<(string Repository, string Upstream, string Bin, string Marker)> CreatePlantedTrueFetcherAsync()
    {
        (string upstream, _) = await HostileRepository.CreateCommittedAsync(_base, "upstream", Token);
        (string alternate, _) = await HostileRepository.CreateCommittedAsync(_base, "alternate", Token);
        (string repository, _) = await HostileRepository.CreateCommittedAsync(_base, "checkout", Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "remote", "add", "origin", "file://" + upstream);
        await File.WriteAllTextAsync(
            Path.Combine(repository, ".git", "objects", "info", "alternates"),
            Path.Combine(alternate, ".git", "objects") + "\n",
            Token);

        string bin = Directory.CreateDirectory(Path.Combine(repository, "bin")).FullName;
        (string script, string marker) = await HostileRepository.MarkerScriptAsync(_base, "planted-true", Token, exitCode: 0);
        string planted = Path.Combine(bin, "true");
        File.Copy(script, planted, overwrite: true);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(planted, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return (repository, upstream, bin, marker);
    }

    private static void PutFirstOnPath(ProcessStartInfo startInfo, string bin)
        => startInfo.Environment["PATH"] = bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");

    [Fact]
    public async Task Control_AnAlternateRefsCommandTrueRunsTheCheckoutsTrueAsync()
    {
        (string repository, _, string bin, string marker) = await CreatePlantedTrueFetcherAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(
            repository,
            ["-c", "core.alternateRefsCommand=true", .. _corpusFetch],
            Token,
            start => PutFirstOnPath(start, bin));

        Assert.True(File.Exists(marker), "the planted true did not run: " + run.Describe());
    }

    [Fact]
    public async Task WithAPlantedTrueFirstOnThePath_AFetchThroughTheOptOutRunsItNotAsync()
    {
        (string repository, string upstream, string bin, string marker) = await CreatePlantedTrueFetcherAsync();
        string head = await HostileRepository.SetUpAsync(upstream, Token, "rev-parse", "HEAD");

        FixtureGitRun run = await HostileRepository.RunAsync(
            repository,
            _corpusFetch,
            Token,
            start =>
            {
                GitEnvironment.ApplyAllowingFetch(start, start.WorkingDirectory);
                start.Environment["GIT_ALLOW_PROTOCOL"] = "file";
                PutFirstOnPath(start, bin);
            });

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(head, await HostileRepository.SetUpAsync(repository, Token, "rev-parse", "refs/remotes/origin/main"));
        Assert.False(File.Exists(marker), "the planted true ran: " + run.Describe());
    }

    [Fact]
    public async Task Control_AnAskPassTrueRunsTheCheckoutsTrueAsync()
    {
        (string repository, _, string bin, string marker) = await CreatePlantedTrueFetcherAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(
            repository,
            _credentialFill,
            Token,
            start =>
            {
                start.Environment["GIT_ASKPASS"] = "true";
                PutFirstOnPath(start, bin);
            },
            CredentialRequest);

        Assert.True(File.Exists(marker), "the planted true did not run: " + run.Describe());
    }

    [Theory]
    [MemberData(nameof(GateMethods))]
    public async Task WithAPlantedTrueFirstOnThePath_ThePromptOfTheGatesGitRunsItNotAsync(string method)
    {
        (string repository, _, string bin, string marker) = await CreatePlantedTrueFetcherAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(
            repository,
            _credentialFill,
            Token,
            start =>
            {
                Gate(method)(start);
                PutFirstOnPath(start, bin);
            },
            CredentialRequest);

        Assert.False(File.Exists(marker), "the planted true ran: " + run.Describe());
    }
}
