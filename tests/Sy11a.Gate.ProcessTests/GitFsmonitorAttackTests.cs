using System.Diagnostics;
using Sy11a.Gate.Affected;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// A <c>core.fsmonitor</c> command cannot run through a gate's git (#893), neither from the repository config nor from an
/// inherited <c>GIT_CONFIG_COUNT</c>/<c>GIT_CONFIG_KEY_0</c>/<c>GIT_CONFIG_VALUE_0</c>. The control shows the plain git does
/// run the command on an untracked listing; the gate's real-index reads (<see cref="GitChanges"/>) leave no marker. Real
/// git, no network; Unix only, the command is a shell script.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitFsmonitorAttackTests : IDisposable
{
    private readonly ProcessStateScope _state = new("GIT_CONFIG_COUNT", "GIT_CONFIG_KEY_0", "GIT_CONFIG_VALUE_0");

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-fsmonitor-").FullName);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Marker => Path.Combine(_base, "fsmonitor-ran");

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    // A repository on main with one committed file and one untracked file, and the script that leaves the marker. With
    // inConfig, the repository config names the script as core.fsmonitor.
    private async Task<(string Repository, string Script)> CreateAsync(bool inConfig)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fsmonitor command is a shell script");
        string repository = Path.Combine(_base, "repo");
        _ = Directory.CreateDirectory(repository);
        _ = await HostileRepository.SetUpAsync(repository, Token, "init", "--quiet", "--initial-branch=main");
        await File.WriteAllTextAsync(Path.Combine(repository, "tracked.txt"), "tracked\n", Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "add", "tracked.txt");
        _ = await HostileRepository.SetUpAsync(repository, Token, "commit", "--quiet", "-m", "one");
        await File.WriteAllTextAsync(Path.Combine(repository, "untracked.txt"), "untracked\n", Token);

        string script = Path.Combine(_base, "fsmonitor.sh");
        await File.WriteAllTextAsync(script, "#!/bin/sh\ntouch '" + Marker + "'\nexit 1\n", Token);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        if (inConfig)
        {
            _ = await HostileRepository.SetUpAsync(repository, Token, "config", "core.fsmonitor", script);
        }

        return (repository, script);
    }

    private static Action<ProcessStartInfo> InheritFsmonitor(string script)
    {
        return start =>
        {
            start.Environment["GIT_CONFIG_COUNT"] = "1";
            start.Environment["GIT_CONFIG_KEY_0"] = "core.fsmonitor";
            start.Environment["GIT_CONFIG_VALUE_0"] = script;
        };
    }

    private static void InheritInProcess(string script)
    {
        Environment.SetEnvironmentVariable("GIT_CONFIG_COUNT", "1");
        Environment.SetEnvironmentVariable("GIT_CONFIG_KEY_0", "core.fsmonitor");
        Environment.SetEnvironmentVariable("GIT_CONFIG_VALUE_0", script);
    }

    [Fact]
    public async Task Control_APlainUntrackedListingRunsTheConfiguredCommandAsync()
    {
        (string repository, _) = await CreateAsync(inConfig: true);

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["ls-files", "--others"], Token);

        Assert.True(File.Exists(Marker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task ListWorkingTreeFilesNeverRunsTheConfiguredCommandAsync()
    {
        (string repository, _) = await CreateAsync(inConfig: true);

        IReadOnlyList<string> files = await GitChanges.ListWorkingTreeFilesAsync(repository, Token);

        Assert.Equal(["tracked.txt", "untracked.txt"], files.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.False(File.Exists(Marker), "the gate's untracked listing ran core.fsmonitor");
    }

    [Fact]
    public async Task GetDiffAndUntrackedNeverRunTheConfiguredCommandAsync()
    {
        (string repository, _) = await CreateAsync(inConfig: true);

        ChangeSet changes = await GitChanges.GetAsync(repository, "HEAD", Token);

        Assert.Contains("untracked.txt", changes.ChangedFiles, StringComparer.Ordinal);
        Assert.False(File.Exists(Marker), "the gate's diff --name-only or untracked listing ran core.fsmonitor");
    }

    [Fact]
    public async Task RunGitUntrackedListingNeverRunsTheConfiguredCommandAsync()
    {
        (string repository, _) = await CreateAsync(inConfig: true);

        _ = await GitChanges.RunGitAsync(repository, ["ls-files", "--others"], hint: string.Empty, tempIndex: null, Token);

        Assert.False(File.Exists(Marker), "the gate's ls-files --others ran core.fsmonitor");
    }

    [Fact]
    public async Task Control_AnInheritedConfigCountMakesPlainGitRunTheCommandAsync()
    {
        (string repository, string script) = await CreateAsync(inConfig: false);

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["ls-files", "--others"], Token, InheritFsmonitor(script));

        Assert.True(File.Exists(Marker), "the inherited config does not reach plain git: " + run.Describe());
    }

    [Fact]
    public async Task AnInheritedConfigCountInTheProcess_TheGatesReadsNeverRunTheCommandAsync()
    {
        (string repository, string script) = await CreateAsync(inConfig: false);
        InheritInProcess(script);

        _ = await GitChanges.ListWorkingTreeFilesAsync(repository, Token);
        _ = await GitChanges.GetAsync(repository, "HEAD", Token);

        Assert.False(File.Exists(Marker), "an inherited GIT_CONFIG_COUNT reached the gate's git");
    }
}
