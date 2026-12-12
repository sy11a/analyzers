using System.Globalization;
using System.Text.Json;

namespace Sy11a.Deps.Tests;

/// <summary>
/// <c>sy11a-deps</c> as a process (0011 R-002, R-005, R-010): the entry point, the exit codes and the search for git on the
/// <c>PATH</c> of the run. The search runs per call, but these tests vary the <c>PATH</c> of a child process, so that the
/// whole entry point sees it and the process-wide <c>PATH</c> of the test host stays untouched. The fake <c>git</c> scripts
/// are Unix shell scripts: those tests are skipped on Windows.
/// </summary>
public sealed class CheckCliTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Dictionary<string, string> PathOf(params string[] entries)
        => new(StringComparer.Ordinal) { ["PATH"] = string.Join(Path.PathSeparator, entries) };

    // A `git` that answers `rev-parse --show-toplevel` with the given root, whatever it is asked.
    private static void PlantFakeGit(string directory, string reportedRoot)
    {
        _ = Directory.CreateDirectory(directory);
        string script = Path.Combine(directory, "git");
        File.WriteAllText(script, "#!/bin/sh\nprintf '%s\\n' '" + reportedRoot + "'\n");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    // A PATH-only environment plus a temp cache, so that a run which gets as far as the mirror never reads the machine's own.
    private static Dictionary<string, string> PathAndCacheOf(TempRepository repository, params string[] entries)
    {
        Dictionary<string, string> environment = PathOf(entries);
        environment["XDG_CACHE_HOME"] = Path.Combine(repository.SideDirectory, "cache");
        return environment;
    }

    private static string ReportOf(string root) => Path.Combine(root, "artifacts", "sy11a-deps", "check.sarif");

    // The child process reads its mirror from $XDG_CACHE_HOME/sy11a-deps and the platform from the dotnet that runs it, so a
    // process run of `check` is pinned to the one end that is the same on every machine: an empty cache, where the head's
    // reads (the repository, its commit, tree and projects) succeed and the mirror is missing (SYV-MIRROR, exit 2). The
    // clean and the finding paths run in this process, with a mirror and a platform of the test's own.
    private static Dictionary<string, string> EmptyCacheOf(TempRepository repository)
        => new(StringComparer.Ordinal) { ["XDG_CACHE_HOME"] = Path.Combine(repository.SideDirectory, "cache") };

    [Theory]
    [InlineData("--full")]
    [InlineData("--affected")]
    public async Task A_check_runs_the_entry_point_to_the_mirror_and_writes_sarif_at_the_default_pathAsync(string mode)
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);

        DepsRun run = await DepsTool.RunAsync(repository.WorkDirectory, EmptyCacheOf(repository), Token, "check", mode);

        Assert.True(run.ExitCode is 2, run.Describe());
        SarifDocument sarif = SarifDocument.Read(repository.DefaultSarif);
        Assert.Equal("sy11a-deps", sarif.ToolName);
        Assert.Equal(["SYV-MIRROR", "SYV-MIRROR"], sarif.ProblemIds);
        Assert.Contains("SYV-MIRROR: dotnet-releases-index: missing", run.Error, StringComparison.Ordinal);
        Assert.Contains("sarif: ", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_outside_a_git_work_tree_writes_no_default_sarif_and_says_whyAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await DepsTool.RunAsync(directory.WorkDirectory, environment: null, Token, "check", "--full");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYV-NOREPO", run.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(directory.DefaultSarif), run.Describe());
        Assert.False(Directory.Exists(directory.ReportDirectory), run.Describe());
        Assert.Equal("sarif: none (the root of the repository is unknown)", LastLine(run.Output));
    }

    [Fact]
    public async Task Outside_a_git_work_tree_a_fully_qualified_output_is_still_writtenAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string output = Path.Combine(directory.SideDirectory, "out", "r.sarif");

        DepsRun run = await DepsTool.RunAsync(directory.WorkDirectory, environment: null, Token, "check", "--full", "--output", output);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYV-NOREPO", SarifDocument.Read(output).ProblemIds, StringComparer.Ordinal);
        Assert.False(File.Exists(directory.DefaultSarif), run.Describe());
        Assert.Contains("sarif: " + output, run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_without_a_mode_exits_2_with_SYV_USAGEAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);

        DepsRun run = await DepsTool.RunAsync(repository.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYV-USAGE", SarifDocument.Read(repository.DefaultSarif).ProblemIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_parse_error_exits_2_through_the_entry_pointAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await DepsTool.RunAsync(directory.WorkDirectory, environment: null, Token, "check", "--bogus");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("--bogus", run.Error, StringComparison.Ordinal);
    }

    // The child process reads its mirror from $XDG_CACHE_HOME/sy11a-deps: a temp directory, never the user's cache.
    private static Dictionary<string, string> CacheOf(string cacheHome)
        => new(StringComparer.Ordinal) { ["XDG_CACHE_HOME"] = cacheHome };

    [Fact]
    public async Task Host_over_an_empty_mirror_exits_2_with_SYV_MIRROR_through_the_entry_pointAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string cache = Path.Combine(directory.SideDirectory, "cache");

        DepsRun run = await DepsTool.RunAsync(directory.WorkDirectory, CacheOf(cache), Token, "host");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYV-MIRROR: dotnet-releases-index: missing", run.Error, StringComparison.Ordinal);
        Assert.Contains("SYV-MIRROR: cisa-kev: missing", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Host_over_a_mirror_older_than_48_hours_exits_2_through_the_entry_pointAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string cache = Path.Combine(directory.SideDirectory, "cache");
        MirrorFixtures.Seed(Path.Combine(cache, "sy11a-deps"), DateTimeOffset.UtcNow.AddHours(-49));

        DepsRun run = await DepsTool.RunAsync(directory.WorkDirectory, CacheOf(cache), Token, "host");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYV-MIRROR: cisa-kev: older than 48 hours", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Scan_stamps_the_run_time_from_the_system_clockAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string cache = Path.Combine(directory.SideDirectory, "cache");
        MirrorFixtures.SeedWithChannel11(Path.Combine(cache, "sy11a-deps"), DateTimeOffset.UtcNow.AddMinutes(-1));
        DateTimeOffset before = DateTimeOffset.UtcNow;

        DepsRun run = await DepsTool.RunAsync(directory.WorkDirectory, CacheOf(cache), Token, "scan", "--root", directory.SideDirectory);

        // The child reads the platform from the dotnet that runs it, so the machine's own findings may fail the run (exit 1);
        // the stamp of the system clock is the assertion, whatever the machine's dotnet carries.
        Assert.True(run.ExitCode is 0 or 1, run.Describe());
        using JsonDocument document = JsonDocument.Parse(run.Output);
        DateTimeOffset runTime = DateTimeOffset.Parse(document.RootElement.GetProperty("runTime").GetString()!, CultureInfo.InvariantCulture);
        Assert.InRange(runTime, before, DateTimeOffset.UtcNow.AddMinutes(1));
    }

    [Fact]
    public async Task A_repository_whose_git_cannot_be_run_is_keyed_by_its_checkout_pathAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string cache = Path.Combine(directory.SideDirectory, "cache");
        MirrorFixtures.SeedWithChannel11(Path.Combine(cache, "sy11a-deps"), DateTimeOffset.UtcNow.AddMinutes(-1));
        string root = directory.CreateSideDirectory("root");
        string repository = Path.Combine(root, "app");
        _ = Directory.CreateDirectory(repository);
        _ = await GitCli.RunAsync(repository, Token, "init", "--quiet", "--initial-branch=main");
        await File.WriteAllTextAsync(Path.Combine(repository, "a.csproj"), "<Project/>", Token);
        _ = await GitCli.RunAsync(repository, Token, "add", "-A");
        _ = await GitCli.RunAsync(repository, Token, "commit", "--quiet", "-m", "initial");

        // The child finds no git at all: the group is keyed by the checkout's own path — the last fallback of the walk — and
        // the ref cannot be resolved, so the repository's refusal is one error finding under that key. The mirror rides the
        // seeded cache: the machine's own mirror ages past the 48 hours the gate allows and would refuse the run before the
        // scan begins.
        Dictionary<string, string> environment = PathOf(string.Empty);
        environment["XDG_CACHE_HOME"] = cache;

        DepsRun run = await DepsTool.RunAsync(directory.WorkDirectory, environment, Token, "scan", "--root", root);

        Assert.True(run.ExitCode is 1, run.Describe());
        using JsonDocument document = JsonDocument.Parse(run.Output);
        JsonElement finding = Assert.Single(
            document.RootElement.GetProperty("findings").EnumerateArray(),
            candidate => string.Equals(candidate.GetProperty("key").GetString(), repository + "#SYV-TFM#-", StringComparison.Ordinal));
        Assert.Equal("SYV-TFM", finding.GetProperty("rule").GetString());
        Assert.Equal("error", finding.GetProperty("severity").GetString());
    }

    [Fact]
    public async Task With_no_git_on_PATH_check_writes_no_default_sarif_and_says_whyAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string empty = Path.Combine(repository.SideDirectory, "empty-bin");
        _ = Directory.CreateDirectory(empty);

        DepsRun run = await DepsTool.RunAsync(repository.WorkDirectory, PathAndCacheOf(repository, empty), Token, "check", "--full");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYV-NOREPO", run.Output, StringComparison.Ordinal);
        Assert.Contains("git could not be run:", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("not a git work tree", run.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(repository.DefaultSarif), run.Describe());
        Assert.Equal("sarif: none (the root of the repository is unknown)", LastLine(run.Output));
    }

    [Fact]
    public async Task With_an_empty_PATH_check_writes_no_default_sarif_and_says_whyAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);

        DepsRun run = await DepsTool.RunAsync(repository.WorkDirectory, PathAndCacheOf(repository, string.Empty), Token, "check", "--full");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYV-NOREPO", run.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(repository.DefaultSarif), run.Describe());
        Assert.Equal("sarif: none (the root of the repository is unknown)", LastLine(run.Output));
    }

    // The last line of stdout, without its line break.
    private static string LastLine(string output)
        => output.TrimEnd('\r', '\n').Split('\n')[^1].TrimEnd('\r');

    [Fact]
    public async Task A_git_in_the_current_directory_is_not_run_when_PATH_names_it_as_empty_relative_or_dot_entriesAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "the fake git is a shell script");
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string decoyRoot = Path.Combine(repository.SideDirectory, "decoy-root");
        _ = Directory.CreateDirectory(decoyRoot);
        PlantFakeGit(repository.WorkDirectory, decoyRoot);
        PlantFakeGit(Path.Combine(repository.WorkDirectory, "bin"), decoyRoot);
        PlantFakeGit(Path.Combine(repository.WorkDirectory, "tools", "nested"), decoyRoot);
        string emptyBin = Path.Combine(repository.SideDirectory, "empty-bin");
        _ = Directory.CreateDirectory(emptyBin);

        DepsRun run = await DepsTool.RunAsync(
            repository.WorkDirectory,
            PathAndCacheOf(
                repository,
                string.Empty,
                "bin",
                ".",
                repository.WorkDirectory,
                repository.WorkDirectory + Path.DirectorySeparatorChar,
                Path.Combine(repository.WorkDirectory, "bin"),
                Path.Combine(repository.WorkDirectory, "tools", "nested"),
                Path.Combine(repository.WorkDirectory, "tools", "nested") + Path.DirectorySeparatorChar,
                emptyBin),
            Token,
            "check",
            "--full");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYV-NOREPO", run.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(repository.DefaultSarif), run.Describe());
        Assert.False(File.Exists(ReportOf(decoyRoot)), run.Describe());
    }

    [Fact]
    public async Task The_first_absolute_PATH_entry_holding_git_is_the_one_judged_and_a_user_owned_one_is_refusedAsync()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "the fake git is a shell script");
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string decoyRoot = Path.Combine(repository.SideDirectory, "decoy-root");
        string firstRoot = Path.Combine(repository.SideDirectory, "first-root");
        string secondRoot = Path.Combine(repository.SideDirectory, "second-root");
        _ = Directory.CreateDirectory(decoyRoot);
        _ = Directory.CreateDirectory(firstRoot);
        _ = Directory.CreateDirectory(secondRoot);
        PlantFakeGit(repository.WorkDirectory, decoyRoot);
        PlantFakeGit(Path.Combine(repository.WorkDirectory, "bin"), decoyRoot);
        string noGit = Path.Combine(repository.SideDirectory, "no-git-bin");
        _ = Directory.CreateDirectory(noGit);
        string firstBin = Path.Combine(repository.SideDirectory, "first-bin");
        string secondBin = Path.Combine(repository.SideDirectory, "second-bin");
        PlantFakeGit(firstBin, firstRoot);
        PlantFakeGit(secondBin, secondRoot);

        DepsRun run = await DepsTool.RunAsync(
            repository.WorkDirectory,
            PathAndCacheOf(repository, string.Empty, "bin", repository.WorkDirectory, noGit, firstBin, secondBin),
            Token,
            "check",
            "--full");

        // The tool is a child process, which cannot carry the ownership seam, so the real ownership read judges the fake
        // gits: they are the test user's own. The first absolute PATH entry holding git is the one judged - the decoys in
        // the checkout, the empty and the relative entry never are - and the ownership check (#1042) refuses it, naming
        // its directory. The lookup does not scan on to the second git: no run, no report under any fake's root.
        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYV-NOREPO", run.Output, StringComparison.Ordinal);
        Assert.Contains(firstBin, run.Output, StringComparison.Ordinal);
        Assert.Contains("not root (uid 0)", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(secondBin, run.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(ReportOf(firstRoot)), run.Describe());
        Assert.False(File.Exists(ReportOf(secondRoot)), run.Describe());
        Assert.False(File.Exists(ReportOf(decoyRoot)), run.Describe());
    }
}
