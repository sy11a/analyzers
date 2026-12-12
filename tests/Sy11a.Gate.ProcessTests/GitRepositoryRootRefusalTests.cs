using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The repository-root probe splits a failed <c>git rev-parse --show-toplevel</c> by git's own words (N13 slice C, m10): the
/// failure that says "not a git repository" is the directory that is no repository and keeps the caller's fallback, and every
/// other failure - a malformed <c>.git/config</c>, a dubious ownership - is a refusal that carries git's own stderr, escaped,
/// and never falls back to a lexical root. The probe pins git's messages to the C locale, so a translated message is never
/// read as a refusal. The tests change the <c>PATH</c>, the locale words and the current directory of the process, and put
/// them back.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitRepositoryRootRefusalTests : IDisposable
{
    private readonly ProcessStateScope _state = new("GIT_DIR", "GIT_WORK_TREE", "LANGUAGE", "LC_ALL");

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-gitroot-refusal-").FullName);

    public GitRepositoryRootRefusalTests()
    {
        // Outside every fixture: the resolver skips PATH entries below the current directory.
        string outside = Path.Combine(_base, "outside");
        _ = Directory.CreateDirectory(outside);
        Directory.SetCurrentDirectory(outside);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        RootOwnedSeam.Reset();
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    private string CreateDirectory(params string[] parts)
    {
        string directory = Path.Combine([_base, .. parts]);
        _ = Directory.CreateDirectory(directory);
        return directory;
    }

    // A planted git as the only entry of the PATH, answered as root-owned.
    private async Task PlantGitAsync(string body)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the planted git is a shell script");
        string bin = CreateDirectory("bin");
        _ = await PlantedGit.PlantAsync(bin, "#!/bin/sh\n" + body + "\n", Token);
        ProcessStateScope.SetPath(bin);
        RootOwnedSeam.Set();
    }

    private static string Refusal(TargetRepositoryRootResult result)
    {
        Assert.False(result.TryResolve(out string? root, out string? refusal), "expected a refusal, got the root " + root);
        return refusal;
    }

    [Fact]
    public async Task AMalformedGitConfigIsRefusedWithGitsOwnWordsAndNoLexicalFallbackAsync()
    {
        string repository = await RealGit.InitAsync(_base, "repo", Token);
        string sub = CreateDirectory("repo", "a");
        await File.WriteAllTextAsync(Path.Combine(repository, ".git", "config"), "[core\n\tbroken\n", Token);

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(sub);

        Assert.Null(probe.Root);
        Assert.NotNull(probe.Refusal);
        Assert.Contains("bad config line", probe.Refusal, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", probe.Refusal, StringComparison.Ordinal);
        Assert.Null(GitRepositoryRoot.Resolve(sub));
        string refusal = Refusal(TargetRepositoryRoot.Resolve(sub, directory => GitRepositoryRoot.ShowToplevel(directory)));
        Assert.Contains("cannot be verified", refusal, StringComparison.Ordinal);
        Assert.Contains("bad config line", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADubiousOwnershipIsRefusedWithGitsOwnWordsAndNoLexicalFallbackAsync()
    {
        string repository = await RealGit.InitAsync(_base, "repo", Token);
        string sub = CreateDirectory("repo", "a");

        // The real git, told by its own test switch that the repository belongs to another user: the dubious-ownership
        // refusal git gives a checkout of another user, without a second user on the machine. No global config, so no
        // safe.directory of the machine's user trusts it.
        await PlantGitAsync(
            "GIT_TEST_ASSUME_DIFFERENT_OWNER=1\nGIT_CONFIG_GLOBAL=/dev/null\nexport GIT_TEST_ASSUME_DIFFERENT_OWNER GIT_CONFIG_GLOBAL\n"
            + "exec /usr/bin/git \"$@\"");

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(sub);

        Assert.Null(probe.Root);
        Assert.NotNull(probe.Refusal);
        Assert.Contains("dubious ownership", probe.Refusal, StringComparison.Ordinal);
        Assert.Contains(repository, probe.Refusal, StringComparison.Ordinal);
        Assert.Null(GitRepositoryRoot.Resolve(sub));
    }

    [Fact]
    public async Task TheStderrOfARefusalIsEscapedAsync()
    {
        await PlantGitAsync("printf 'fatal: `evil`\\001\\\\n\\nforged\\n' >&2\nexit 128");

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(CreateDirectory("plain"));

        Assert.Null(probe.Root);
        Assert.Equal(@"fatal: \u0060evil\u0060\u0001\\n\u000Aforged", probe.Refusal);
    }

    [Fact]
    public async Task GitsNotAGitRepositoryKeepsTheCallersFallbackAsync()
    {
        await PlantGitAsync("echo 'fatal: not a git repository (or any of the parent directories): .git' >&2\nexit 128");
        string plain = CreateDirectory("plain");

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(plain);

        Assert.Null(probe.Root);
        Assert.Null(probe.Refusal);
        Assert.Equal(plain, GitRepositoryRoot.Resolve(plain));
    }

    // A value of the checkout's own config that spells git's no-repository words: git echoes the malformed value in its
    // refusal, so the words stand in the middle of the stderr - the probe reads them at its start only (m2).
    [Theory]
    [InlineData("bare", "bad boolean config value")]
    [InlineData("repositoryformatversion", "bad numeric config value")]
    public async Task AConfigValueThatSpellsNotAGitRepositoryIsARefusalNotNoRepositoryAsync(string key, string gitsWords)
    {
        string repository = await RealGit.InitAsync(_base, "repo", Token);
        string sub = CreateDirectory("repo", "a");
        await File.AppendAllTextAsync(
            Path.Combine(repository, ".git", "config"), $"[core]\n\t{key} = \"fatal: not a git repository\"\n", Token);

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(sub);

        Assert.Null(probe.Root);
        Assert.NotNull(probe.Refusal);
        Assert.StartsWith("fatal: " + gitsWords, probe.Refusal, StringComparison.Ordinal);
        Assert.Contains("not a git repository", probe.Refusal, StringComparison.Ordinal);
        Assert.Null(GitRepositoryRoot.Resolve(sub));
        string refusal = Refusal(TargetRepositoryRoot.Resolve(sub, directory => GitRepositoryRoot.ShowToplevel(directory)));
        Assert.Contains(gitsWords, refusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GitsNoRepositoryWordsBehindAnotherFirstLineAreARefusalAsync()
    {
        await PlantGitAsync(
            "echo 'error: a line of its own first' >&2\n"
            + "echo 'fatal: not a git repository (or any of the parent directories): .git' >&2\nexit 128");

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(CreateDirectory("plain"));

        Assert.Null(probe.Root);
        Assert.NotNull(probe.Refusal);
        Assert.StartsWith("error: a line of its own first", probe.Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void ARealGitInADirectoryOutsideAnyRepositoryIsNoRepository()
    {
        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(CreateDirectory("plain"));

        Assert.Null(probe.Root);
        Assert.Null(probe.Refusal);
    }

    [Fact]
    public async Task TheProbePinsGitsMessagesToTheCLocaleAsync()
    {
        Environment.SetEnvironmentVariable("LANGUAGE", "de");
        Environment.SetEnvironmentVariable("LC_ALL", "de_DE.UTF-8");
        await PlantGitAsync("echo \"lc=$LC_ALL language=${LANGUAGE-unset}\" >&2\nexit 1");

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(CreateDirectory("plain"));

        Assert.Equal("lc=C.UTF-8 language=unset", probe.Refusal);
    }
}
