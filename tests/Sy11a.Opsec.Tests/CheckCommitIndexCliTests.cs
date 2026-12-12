using static Sy11a.Opsec.SmallTests.SyntheticShapes;

namespace Sy11a.Opsec.Tests;

/// <summary>
/// The index a commit hands its pre-commit hook (case 0013 R-003; M1 of the review of #1300/#1305): <c>git commit -a</c>,
/// <c>git commit &lt;path&gt;</c> and <c>--include</c> run the hook with GIT_INDEX_FILE naming a lock file of the git dir,
/// and <c>.git/index</c> is stale until the commit lands. The staged run reads the index git named - after checking it is a
/// regular file inside the git dir - and refuses with exit 2 on any other; it never falls back to <c>.git/index</c>. The
/// whole-index run does the same (n7 of the review of #1307: a hook that runs <c>check --full</c> read the stale index). The
/// staged diff also lists a gitlink a <c>.gitmodules</c> entry tells git to ignore (m6). Every value is synthetic.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class CheckCommitIndexCliTests
{
    private const string IndexVariable = "GIT_INDEX_FILE";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string Secret { get; } = Token("ghp_", 'Q', 36);

    // The built tool as the repository's pre-commit hook, the way an installed hook runs it: in the work tree's root, with the
    // environment git gives a hook - in the mode the row names.
    private static void InstallHook(OpsecFixture fixture, string mode)
    {
        string hook = Path.Combine(fixture.Repository, ".git", "hooks", "pre-commit");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        File.WriteAllText(hook, "#!/bin/sh\nexec dotnet '" + OpsecTool.ToolPath + "' check " + mode + "\n");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static async Task<(int ExitCode, string Output, string Error)> CommitAsync(OpsecFixture fixture, params string[] arguments)
    {
        (int exitCode, string output, string error) = await RealGit.TryRunAsync(
            fixture.Repository,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [OpsecTool.ListVariable] = fixture.ListPath,
                ["DOTNET_NOLOGO"] = "1",
                ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            },
            Cancel,
            ["commit", "--quiet", "-m", "change", .. arguments]);
        return (exitCode, output, error);
    }

    private static async Task<OpsecFixture> HookedAsync(string mode)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fixture installs a POSIX shell hook");
        OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        await fixture.CommitAsync(("config/app.ini", "clean\n"));
        InstallHook(fixture, mode);
        return fixture;
    }

    [Theory]
    [InlineData("--staged", "-a")]
    [InlineData("--staged", "config/app.ini")]
    [InlineData("--staged", "--include config/app.ini")]
    [InlineData("--full", "-a")]
    [InlineData("--full", "config/app.ini")]
    [InlineData("--full", "--include config/app.ini")]
    public async Task A_commit_that_stages_through_its_own_index_is_refused_by_the_hookAsync(string mode, string commitArguments)
    {
        using OpsecFixture fixture = await HookedAsync(mode);
        string head = await RealGit.ParseAsync(fixture.Repository, "HEAD", Cancel);
        // The tracked file is edited in the working tree only: the commit itself stages it, into the index it hands the hook.
        fixture.Write("config/app.ini", "clean\ntoken = " + Secret + "\n");

        (int exitCode, string output, string error) = await CommitAsync(fixture, commitArguments.Split(' '));

        Assert.True(exitCode is not 0, "the commit went through: " + output + error);
        Assert.Contains("REFUSE SYO0002 block", error, StringComparison.Ordinal);
        Assert.Equal(head, await RealGit.ParseAsync(fixture.Repository, "HEAD", Cancel));
    }

    [Theory]
    [InlineData("--staged", "-a")]
    [InlineData("--staged", "config/app.ini")]
    [InlineData("--full", "-a")]
    public async Task A_clean_commit_through_its_own_index_passes_the_hookAsync(string mode, string commitArguments)
    {
        using OpsecFixture fixture = await HookedAsync(mode);
        string head = await RealGit.ParseAsync(fixture.Repository, "HEAD", Cancel);
        fixture.Write("config/app.ini", "clean\nstill clean\n");

        (int exitCode, string output, string error) = await CommitAsync(fixture, commitArguments.Split(' '));

        Assert.True(exitCode is 0, output + error);
        Assert.NotEqual(head, await RealGit.ParseAsync(fixture.Repository, "HEAD", Cancel), StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_commit_of_the_staged_index_is_refused_by_the_hookAsync()
    {
        using OpsecFixture fixture = await HookedAsync("--staged");
        string head = await RealGit.ParseAsync(fixture.Repository, "HEAD", Cancel);
        await fixture.StageAsync("config/app.ini", "token = " + Secret + "\n");

        (int exitCode, _, string error) = await CommitAsync(fixture);

        Assert.True(exitCode is not 0, error);
        Assert.Contains("REFUSE SYO0002 block", error, StringComparison.Ordinal);
        Assert.Equal(head, await RealGit.ParseAsync(fixture.Repository, "HEAD", Cancel));
    }

    [Theory]
    // The default index named explicitly, and a second index inside the git dir: both are the index of the run.
    [InlineData("--staged", "index")]
    [InlineData("--staged", "alt-index")]
    [InlineData("--full", "alt-index")]
    public async Task A_named_index_inside_the_git_dir_is_the_index_the_run_readsAsync(string mode, string name)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        string index = Path.Combine(fixture.Repository, ".git", name);
        Dictionary<string, string> environment = new(StringComparer.Ordinal) { [IndexVariable] = index };
        (int readExit, _, string readError) = await RealGit.TryRunAsync(fixture.Repository, environment, Cancel, "read-tree", "HEAD");
        Assert.True(readExit is 0, readError);
        fixture.Write("keys.txt", Secret + "\n");
        (int addExit, _, string addError) = await RealGit.TryRunAsync(fixture.Repository, environment, Cancel, "add", "--", "keys.txt");
        Assert.True(addExit is 0, addError);

        OpsecRun run = await OpsecTool.RunChildAsync(fixture.Repository, fixture.ListPath, environment, "check", mode);

        Assert.True(run.ExitCode is 1, run.Describe());
        (string ruleId, string uri, int line, int column, _) = Assert.Single(new OpsecResult(run, fixture.DefaultSarif).Sarif.Results);
        Assert.Equal(("SYO0002", "keys.txt", 1, 1), (ruleId, uri, line, column));
    }

    [Theory]
    [InlineData("--staged", "outside the git dir")]
    [InlineData("--staged", "a symbolic link in the git dir")]
    [InlineData("--staged", "missing")]
    [InlineData("--full", "outside the git dir")]
    [InlineData("--full", "a symbolic link in the git dir")]
    [InlineData("--full", "missing")]
    public async Task A_named_index_that_is_no_regular_file_of_the_git_dir_exits_2Async(string mode, string shape)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        // The default index holds a staged hit: a run that fell back to it would answer exit 1, not the refusal.
        await fixture.StageAsync("keys.txt", Secret + "\n");
        string defaultIndex = Path.Combine(fixture.Repository, ".git", "index");
        string named;
        switch (shape)
        {
            case "outside the git dir":
                {
                    named = Path.Combine(fixture.SideDirectory, "index");
                    File.Copy(defaultIndex, named);
                    break;
                }

            case "a symbolic link in the git dir":
                {
                    Assert.SkipWhen(OperatingSystem.IsWindows(), "the fixture creates a POSIX symbolic link");
                    named = Path.Combine(fixture.Repository, ".git", "linked-index");
                    _ = File.CreateSymbolicLink(named, defaultIndex);
                    break;
                }

            default:
                {
                    named = Path.Combine(fixture.Repository, ".git", "absent-index");
                    break;
                }
        }

        OpsecRun run = await OpsecTool.RunChildAsync(
            fixture.Repository,
            fixture.ListPath,
            new Dictionary<string, string>(StringComparer.Ordinal) { [IndexVariable] = named },
            "check",
            mode);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Empty(new OpsecResult(run, fixture.DefaultSarif).Sarif.Results);
        string refuse = Assert.Single(run.RefuseLines);
        Assert.Contains(" cannot-run ", refuse, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.SideDirectory, run.Output + run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_staged_gitlink_of_a_submodule_git_is_told_to_ignore_is_still_scanned_by_its_pathAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        fixture.Write(".gitmodules", "[submodule \"lib\"]\n\tpath = zzqvendor-lib\n\turl = ./lib\n\tignore = all\n");
        await fixture.GitAsync("add", "--", ".gitmodules");
        await fixture.GitAsync("update-index", "--add", "--cacheinfo", "160000," + new string('1', 40) + ",zzqvendor-lib");
        // A plain commit, not CommitAllAsync: `add -A` would stage the gitlink's missing directory as a deletion.
        await fixture.GitAsync("commit", "--quiet", "-m", "submodule");
        // The gitlink moves to another commit: `ignore = all` hides that change from a plain `git diff --cached`.
        await fixture.GitAsync("update-index", "--cacheinfo", "160000," + new string('2', 40) + ",zzqvendor-lib");

        OpsecResult result = await fixture.CheckAsync(1, "check", "--staged");

        Assert.Equal(("***-lib", 1, 1, "protected identifier (list entry 1)"), result.SingleHit());
        result.AssertHeader("gitlinks: 1");
    }
}
