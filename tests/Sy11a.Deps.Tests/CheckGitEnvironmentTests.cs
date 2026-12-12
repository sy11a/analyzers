namespace Sy11a.Deps.Tests;

/// <summary>
/// The environment git runs in (0011 R-005): no <c>GIT_*</c> variable of the caller reaches it, so a <c>GIT_DIR</c> or a
/// config injected through <c>GIT_CONFIG_PARAMETERS</c> or <c>GIT_CONFIG_COUNT</c> neither moves the run to another
/// repository nor starts a program, and a <c>git</c> that stands in the repository under check is not run even when the
/// <c>PATH</c> names its directory. Child processes of the built dll: the environment is read once per process. Unix only:
/// the planted programs are shell scripts.
/// </summary>
public sealed class CheckGitEnvironmentTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string PlantScript(string path, string body)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    // The child process reads its mirror from $XDG_CACHE_HOME/sy11a-deps: an empty temp directory, never the user's cache, so
    // that every run ends the same way on every machine — at the mirror, which is missing (SYV-MIRROR, exit 2). Getting there
    // proves the git reads of the head (the work tree, the commit, the tree, the settings and the projects) ran in the
    // repository under check.
    private static Dictionary<string, string> WithEmptyCache(TempRepository repository, Dictionary<string, string> environment)
    {
        environment["XDG_CACHE_HOME"] = Path.Combine(repository.SideDirectory, "cache");
        return environment;
    }

    private static void AssertReachedTheMirror(TempRepository repository, DepsRun run)
    {
        Assert.True(run.ExitCode is 2, run.Describe());
        SarifDocument sarif = SarifDocument.Read(repository.DefaultSarif);
        Assert.Equal("sy11a-deps", sarif.ToolName);
        Assert.NotEmpty(sarif.ProblemIds);
        Assert.All(sarif.ProblemIds, id => Assert.Equal("SYV-MIRROR", id));
        Assert.Contains("sarif: " + repository.DefaultSarif, run.Output, StringComparison.Ordinal);
    }

    // The run reached the mirror of the repository under check and wrote nothing into the other repository.
    private static void AssertRanInTheRepository(TempRepository repository, TempRepository other, DepsRun run)
    {
        AssertReachedTheMirror(repository, run);
        Assert.False(Directory.Exists(Path.Combine(other.WorkDirectory, "artifacts")), run.Describe());
    }

    [Fact]
    public async Task A_GIT_DIR_and_a_GIT_WORK_TREE_in_the_environment_do_not_move_the_run_to_another_repositoryAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        using TempRepository other = await TempRepository.CreateAsync(Token);
        Dictionary<string, string> environment = new(StringComparer.Ordinal)
        {
            ["GIT_DIR"] = Path.Combine(other.WorkDirectory, ".git"),
            ["GIT_WORK_TREE"] = other.WorkDirectory,
        };

        DepsRun run = await DepsTool.RunAsync(repository.WorkDirectory, WithEmptyCache(repository, environment), Token, "check", "--full");

        AssertRanInTheRepository(repository, other, run);
    }

    [Fact]
    public async Task A_bad_boolean_in_GIT_CONFIG_PARAMETERS_does_not_reach_gitAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        using TempRepository other = await TempRepository.CreateAsync(Token);
        Dictionary<string, string> environment = new(StringComparer.Ordinal)
        {
            ["GIT_CONFIG_PARAMETERS"] = "'core.bare=notabool'",
        };

        DepsRun run = await DepsTool.RunAsync(repository.WorkDirectory, WithEmptyCache(repository, environment), Token, "check", "--full");

        AssertRanInTheRepository(repository, other, run);
    }

    [Fact]
    public async Task A_bad_boolean_in_GIT_CONFIG_COUNT_variables_does_not_reach_gitAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        using TempRepository other = await TempRepository.CreateAsync(Token);
        Dictionary<string, string> environment = new(StringComparer.Ordinal)
        {
            ["GIT_CONFIG_COUNT"] = "1",
            ["GIT_CONFIG_KEY_0"] = "core.bare",
            ["GIT_CONFIG_VALUE_0"] = "notabool",
        };

        DepsRun run = await DepsTool.RunAsync(repository.WorkDirectory, WithEmptyCache(repository, environment), Token, "check", "--full");

        AssertRanInTheRepository(repository, other, run);
    }

    [Fact]
    public async Task A_git_in_the_bin_directory_of_the_repository_is_not_run_when_PATH_starts_with_that_directoryAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "the planted program is a shell script");
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string marker = Path.Combine(repository.SideDirectory, "git.marker");
        string decoyRoot = Path.Combine(repository.SideDirectory, "decoy-root");
        _ = Directory.CreateDirectory(decoyRoot);
        string bin = Path.Combine(repository.WorkDirectory, "bin");
        _ = PlantScript(Path.Combine(bin, "git"), "echo ran > '" + marker + "'\nprintf '%s\\n' '" + decoyRoot + "'");
        Dictionary<string, string> environment = new(StringComparer.Ordinal)
        {
            ["PATH"] = bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
        };

        DepsRun run = await DepsTool.RunAsync(repository.WorkDirectory, WithEmptyCache(repository, environment), Token, "check", "--full");

        AssertReachedTheMirror(repository, run);
        Assert.False(File.Exists(marker), "the git of the repository ran. " + run.Describe());
        Assert.False(Directory.Exists(Path.Combine(decoyRoot, "artifacts")), run.Describe());
    }
}
