namespace Sy11a.Deps.Tests;

/// <summary>
/// <c>sy11a-deps check</c> run in this process (0011 R-002, R-010): exit codes, the SARIF report at the default path, the
/// usage errors and the directory that is not a work tree. The process tests in <see cref="CheckCliTests"/> stay as the
/// end-to-end proof.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class CheckInProcessTests
{
    private static readonly FixedTimeProvider _clock = new(new DateTimeOffset(2026, 10, 25, 12, 0, 0, TimeSpan.Zero));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A run that gets as far as the end: the fixture mirror seeded at the clock and a platform at the latest patch, so that a
    // repository with nothing wrong in its head is clean. The plain runs stop before the mirror is read.
    private static DepsInvocation SeededIn(TempRepository repository, string workingDirectory, params string[] arguments)
    {
        MirrorFixtures.Seed(CheckHarness.MirrorDirectory(repository), _clock.GetUtcNow());
        return new DepsInvocation(
            workingDirectory,
            _clock,
            MirrorFixtures.ReadOnly(CheckHarness.MirrorDirectory(repository)),
            PlatformFixtures.AtLatestSeam(),
            arguments);
    }

    [Theory]
    [InlineData("--full")]
    [InlineData("--affected")]
    public async Task A_clean_check_exits_0_and_writes_sarif_at_the_default_path_naming_no_ruleAsync(string mode)
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);

        DepsRun run = await InProcessDeps.RunAsync(SeededIn(repository, repository.WorkDirectory, "check", mode), Token);

        DepsAssert.Succeeded(run);
        Assert.True(File.Exists(repository.DefaultSarif), run.Describe());
        SarifDocument sarif = SarifDocument.Read(repository.DefaultSarif);
        Assert.Equal("sy11a-deps", sarif.ToolName);
        Assert.Empty(sarif.RuleIds);
        Assert.Equal(0, sarif.ResultCount);
        Assert.Empty(sarif.ProblemIds);
        Assert.Contains("sarif: " + repository.DefaultSarif, run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_run_from_a_subdirectory_reports_at_the_work_tree_rootAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string sub = Path.Combine(repository.WorkDirectory, "src", "deep");
        _ = Directory.CreateDirectory(sub);

        DepsRun run = await InProcessDeps.RunAsync(SeededIn(repository, sub, "check", "--full"), Token);

        DepsAssert.Succeeded(run);
        Assert.True(File.Exists(repository.DefaultSarif), run.Describe());
        Assert.False(Directory.Exists(Path.Combine(sub, "artifacts")));
    }

    [Fact]
    public async Task Check_with_base_and_head_refs_that_name_refs_exits_0Async()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);

        DepsRun run = await InProcessDeps.RunAsync(SeededIn(repository, repository.WorkDirectory, "check", "--affected", "--base", "origin/master", "--head", "HEAD"), Token);

        DepsAssert.Succeeded(run);
    }

    [Fact]
    public async Task Check_outside_a_git_work_tree_writes_no_default_sarif_and_says_whyAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await InProcessDeps.RunAsync(directory.WorkDirectory, _clock, Token, "check", "--full");

        DepsAssert.Exit(run, 2);
        Assert.Contains("SYV-NOREPO: not a git work tree: ", run.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(directory.DefaultSarif), run.Describe());
        Assert.False(Directory.Exists(directory.ReportDirectory), run.Describe());
        Assert.Equal("sarif: none (the root of the repository is unknown)", LastLine(run.Output));
    }

    [Fact]
    public async Task Check_without_a_mode_exits_2_with_SYV_USAGEAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);

        DepsRun run = await InProcessDeps.RunAsync(repository.WorkDirectory, _clock, Token, "check");

        AssertUsageError(repository, run, "exactly one of --full or --affected");
    }

    [Fact]
    public async Task Check_with_both_modes_exits_2_with_SYV_USAGEAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);

        DepsRun run = await InProcessDeps.RunAsync(repository.WorkDirectory, _clock, Token, "check", "--full", "--affected");

        AssertUsageError(repository, run, "exactly one of --full or --affected");
    }

    [Fact]
    public async Task Check_with_an_empty_base_exits_2_with_SYV_USAGEAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);

        DepsRun run = await InProcessDeps.RunAsync(repository.WorkDirectory, _clock, Token, "check", "--full", "--base", string.Empty);

        AssertUsageError(repository, run, "--base must name a ref");
    }

    [Fact]
    public async Task Check_with_a_dash_prefixed_base_exits_2_with_SYV_USAGEAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);

        DepsRun run = await InProcessDeps.RunAsync(repository.WorkDirectory, _clock, Token, "check", "--full", "--base=--upload-pack=x");

        AssertUsageError(repository, run, "--base must name a ref");
    }

    [Fact]
    public async Task Check_with_an_empty_head_exits_2_with_SYV_USAGEAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);

        DepsRun run = await InProcessDeps.RunAsync(repository.WorkDirectory, _clock, Token, "check", "--affected", "--head", string.Empty);

        AssertUsageError(repository, run, "--head must name a ref");
    }

    [Fact]
    public async Task Check_with_a_dash_prefixed_head_exits_2_with_SYV_USAGEAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);

        DepsRun run = await InProcessDeps.RunAsync(repository.WorkDirectory, _clock, Token, "check", "--affected", "--head=-x");

        AssertUsageError(repository, run, "--head must name a ref");
    }

    [Fact]
    public async Task A_usage_error_outside_a_work_tree_is_still_a_usage_error_and_writes_no_sarifAsync()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();

        DepsRun run = await InProcessDeps.RunAsync(directory.WorkDirectory, _clock, Token, "check");

        DepsAssert.Exit(run, 2);
        Assert.Contains("SYV-USAGE", run.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(directory.DefaultSarif), run.Describe());
        Assert.False(Directory.Exists(directory.ReportDirectory), run.Describe());
        Assert.False(Directory.Exists(Path.Combine(directory.WorkDirectory, "artifacts")), run.Describe());
        Assert.Equal("sarif: none (the root of the repository is unknown)", LastLine(run.Output));
    }

    // The root is looked up even on a refused command line: a usage error run
    // from a subfolder reports under the repository it is in, and the
    // subfolder itself stays clean.
    [Fact]
    public async Task A_usage_error_from_a_subfolder_reports_at_the_work_tree_rootAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string sub = Path.Combine(repository.WorkDirectory, "src", "deep");
        _ = Directory.CreateDirectory(sub);

        DepsRun run = await InProcessDeps.RunAsync(sub, _clock, Token, "check");

        DepsAssert.Exit(run, 2);
        Assert.Contains("SYV-USAGE", SarifDocument.Read(repository.DefaultSarif).ProblemIds, StringComparer.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(sub, "artifacts")), run.Describe());
    }

    [Fact]
    public async Task An_unknown_option_of_check_exits_2_and_names_the_optionAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);

        DepsRun run = await InProcessDeps.RunAsync(repository.WorkDirectory, _clock, Token, "check", "--full", "--bogus-opt");

        DepsAssert.Exit(run, 2);
        Assert.Contains("--bogus-opt", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_subcommand_exits_2Async()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);

        DepsRun run = await InProcessDeps.RunAsync(repository.WorkDirectory, _clock, Token, "bogus");

        DepsAssert.Exit(run, 2);
    }

    [Fact]
    public async Task Without_a_command_the_root_shows_its_help_and_exits_0Async()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);

        DepsRun run = await InProcessDeps.RunAsync(repository.WorkDirectory, _clock, Token);

        DepsAssert.Succeeded(run);
        Assert.Contains("sy11a-deps", run.Output, StringComparison.Ordinal);
        Assert.Contains("check", run.Output, StringComparison.Ordinal);
        Assert.Contains("scan", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_check_help_lists_its_optionsAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);

        DepsRun run = await InProcessDeps.RunAsync(repository.WorkDirectory, _clock, Token, "check", "--help");

        DepsAssert.Succeeded(run);
        Assert.All(["--full", "--affected", "--base", "--head", "--output"], option => Assert.Contains(option, run.Output, StringComparison.Ordinal));
    }

    private static void AssertUsageError(TempRepository repository, DepsRun run, string expectedMessagePart)
    {
        SarifDocument sarif = DepsAssert.Refused(run, repository.DefaultSarif, "SYV-USAGE");
        Assert.Contains(expectedMessagePart, sarif.Text, StringComparison.Ordinal);
        Assert.Contains("SYV-USAGE", run.Output, StringComparison.Ordinal);
    }

    // The last line of stdout, without its line break.
    private static string LastLine(string output)
        => output.TrimEnd('\r', '\n').Split('\n')[^1].TrimEnd('\r');
}
