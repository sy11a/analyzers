namespace Sy11a.Deps.Tests;

/// <summary>
/// Where <c>check</c> writes its SARIF (0011 R-002): the default path inside the checked-out repository is refused when it
/// passes through a symbolic link (<c>SY-WORKSPACE</c>, exit 2, <c>sarif: none (...)</c>) and the link target is left untouched;
/// the same walk covers every output path inside the tree; a path outside the tree is written as given. Unix only: the links are real symbolic links.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class CheckOutputPathTests
{
    private static readonly FixedTimeProvider _clock = new(new DateTimeOffset(2026, 10, 25, 12, 0, 0, TimeSpan.Zero));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The run gets as far as the report: the fixture mirror seeded beside the work tree and a platform at the latest patch, so
    // that the only thing in question is where the report goes.
    private static DepsInvocation FullCheckIn(string workingDirectory, params string[] extra)
    {
        string mirror = MirrorOf(workingDirectory);
        MirrorFixtures.Seed(mirror, _clock.GetUtcNow());
        return new DepsInvocation(workingDirectory, _clock, MirrorFixtures.ReadOnly(mirror), PlatformFixtures.AtLatestSeam(), ["check", "--full", .. extra]);
    }

    // The mirror directory beside the `work` directory of the temp repository the working directory is in.
    private static string MirrorOf(string workingDirectory)
    {
        string directory = workingDirectory;
        while (!string.Equals(Path.GetFileName(directory), "work", StringComparison.Ordinal))
        {
            directory = Path.GetDirectoryName(directory)!;
        }

        return Path.Combine(Path.GetDirectoryName(directory)!, "side", "mirror");
    }

    private static string Outside(TempRepository repository)
    {
        string target = Path.Combine(repository.SideDirectory, "link-target");
        _ = Directory.CreateDirectory(target);
        return target;
    }

    private static void RequireSymlinks()
        => Assert.SkipUnless(!OperatingSystem.IsWindows(), "symbolic links are planted with the Unix file API");

    private static void LinkInWork(TempRepository repository, string name, string target)
        => _ = Directory.CreateSymbolicLink(Path.Combine(repository.WorkDirectory, name), target);

    private static void AssertRefusedAndUntouched(DepsRun run, string target)
    {
        AssertRefused(run);
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    private static async Task<string> PlantVictimAsync(string target)
    {
        string victim = Path.Combine(target, "victim.txt");
        await File.WriteAllTextAsync(victim, "keep", Token);
        return victim;
    }

    private static async Task AssertVictimKeptAsync(string victim, string target)
    {
        Assert.Equal("keep", await File.ReadAllTextAsync(victim, Token));
        Assert.Equal([victim], Directory.GetFileSystemEntries(target));
    }

    private static void AssertRefused(DepsRun run)
    {
        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.StartsWith("sy11a-deps: SY-WORKSPACE: ", run.Error.TrimStart(), StringComparison.Ordinal);
        Assert.DoesNotContain("SYV-OUTPUT", run.Error, StringComparison.Ordinal);
        Assert.Contains("SY-WORKSPACE", run.Output, StringComparison.Ordinal);
        string lastLine = run.Output.TrimEnd().Split('\n')[^1].TrimEnd('\r');
        Assert.StartsWith("sarif: none (", lastLine, StringComparison.Ordinal);
        Assert.EndsWith(")", lastLine, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_symlinked_artifacts_directory_is_refused_and_nothing_is_created_in_the_targetAsync()
    {
        RequireSymlinks();
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string target = Outside(repository);
        LinkInWork(repository, "artifacts", target);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory), Token);

        AssertRefusedAndUntouched(run, target);
    }

    [Fact]
    public async Task A_symlinked_report_directory_is_refused_and_nothing_is_created_in_the_targetAsync()
    {
        RequireSymlinks();
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string target = Outside(repository);
        _ = Directory.CreateDirectory(Path.Combine(repository.WorkDirectory, "artifacts"));
        _ = Directory.CreateSymbolicLink(Path.Combine(repository.WorkDirectory, "artifacts", "sy11a-deps"), target);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory), Token);

        AssertRefusedAndUntouched(run, target);
    }

    [Fact]
    public async Task A_symlinked_sarif_file_is_refused_and_the_existing_target_file_is_unchangedAsync()
    {
        RequireSymlinks();
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string target = Outside(repository);
        string victim = await PlantVictimAsync(target);
        _ = Directory.CreateDirectory(repository.ReportDirectory);
        _ = File.CreateSymbolicLink(repository.DefaultSarif, victim);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory), Token);

        AssertRefused(run);
        await AssertVictimKeptAsync(victim, target);
    }

    [Fact]
    public async Task A_dangling_symlinked_sarif_file_is_refused_and_its_target_is_not_createdAsync()
    {
        RequireSymlinks();
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string target = Outside(repository);
        string missing = Path.Combine(target, "missing.txt");
        _ = Directory.CreateDirectory(repository.ReportDirectory);
        _ = File.CreateSymbolicLink(repository.DefaultSarif, missing);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory), Token);

        AssertRefused(run);
        Assert.False(File.Exists(missing));
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public async Task A_refused_run_still_prints_the_markdown_report_firstAsync()
    {
        RequireSymlinks();
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        LinkInWork(repository, "artifacts", Outside(repository));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory), Token);

        AssertRefused(run);
        Assert.Contains("sy11a-deps", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("sarif: " + repository.DefaultSarif, run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_regular_file_at_the_default_path_is_replaced_by_the_new_reportAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        _ = Directory.CreateDirectory(repository.ReportDirectory);
        await File.WriteAllTextAsync(repository.DefaultSarif, "old", Token);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory), Token);

        DepsAssert.Succeeded(run);
        Assert.Equal("sy11a-deps", SarifDocument.Read(repository.DefaultSarif).ToolName);
        Assert.Equal([repository.DefaultSarif], Directory.GetFileSystemEntries(repository.ReportDirectory));
    }

    [Fact]
    public async Task An_explicit_output_is_written_as_given_even_when_artifacts_is_a_symlinkAsync()
    {
        RequireSymlinks();
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string target = Outside(repository);
        LinkInWork(repository, "artifacts", target);
        string output = Path.Combine(repository.SideDirectory, "out", "r.sarif");

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory, "--output", output), Token);

        DepsAssert.Succeeded(run);
        Assert.Equal("sy11a-deps", SarifDocument.Read(output).ToolName);
        Assert.Contains("sarif: " + output, run.Output, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public async Task An_explicit_output_through_a_symlinked_directory_is_written_through_itAsync()
    {
        RequireSymlinks();
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string target = Outside(repository);
        string link = Path.Combine(repository.SideDirectory, "link");
        _ = Directory.CreateSymbolicLink(link, target);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory, "--output", Path.Combine(link, "r.sarif")), Token);

        DepsAssert.Succeeded(run);
        Assert.True(File.Exists(Path.Combine(target, "r.sarif")), run.Describe());
    }

    [Fact]
    public async Task A_relative_output_is_relative_to_the_work_tree_root_not_to_the_current_directoryAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string sub = Path.Combine(repository.WorkDirectory, "sub");
        _ = Directory.CreateDirectory(sub);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(sub, "--output", "out/r.sarif"), Token);

        DepsAssert.Succeeded(run);
        Assert.True(File.Exists(Path.Combine(repository.WorkDirectory, "out", "r.sarif")), run.Describe());
        Assert.False(Directory.Exists(Path.Combine(sub, "out")));
        Assert.False(File.Exists(repository.DefaultSarif));
    }

    [Fact]
    public async Task A_relative_output_through_a_symlinked_directory_in_the_tree_is_refused_and_the_target_is_untouchedAsync()
    {
        RequireSymlinks();
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string target = Outside(repository);
        LinkInWork(repository, "out", target);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory, "--output", "out/deeper/r.sarif"), Token);

        AssertRefusedAndUntouched(run, target);
    }

    [Fact]
    public async Task An_absolute_output_through_a_symlinked_directory_in_the_tree_is_refused_and_the_target_is_untouchedAsync()
    {
        RequireSymlinks();
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string target = Outside(repository);
        string link = Path.Combine(repository.WorkDirectory, "reports");
        _ = Directory.CreateSymbolicLink(link, target);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory, "--output", Path.Combine(link, "r.sarif")), Token);

        AssertRefusedAndUntouched(run, target);
    }

    [Fact]
    public async Task An_explicit_output_that_is_itself_a_symlink_in_the_tree_is_refused_and_its_target_is_unchangedAsync()
    {
        RequireSymlinks();
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string target = Outside(repository);
        string victim = await PlantVictimAsync(target);
        _ = File.CreateSymbolicLink(Path.Combine(repository.WorkDirectory, "r.sarif"), victim);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory, "--output", "r.sarif"), Token);

        AssertRefused(run);
        await AssertVictimKeptAsync(victim, target);
    }

    [Fact]
    public async Task A_file_named_artifacts_is_a_workspace_refusal_and_not_a_crashAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string artifacts = Path.Combine(repository.WorkDirectory, "artifacts");
        await File.WriteAllTextAsync(artifacts, "tracked file", Token);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory), Token);

        AssertRefused(run);
        Assert.Equal("tracked file", await File.ReadAllTextAsync(artifacts, Token));
    }

    [Fact]
    public async Task A_successful_run_leaves_no_temporary_file_beside_the_reportAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory), Token);

        DepsAssert.Succeeded(run);
        Assert.Equal([repository.DefaultSarif], Directory.GetFileSystemEntries(repository.ReportDirectory));
    }

    [Fact]
    public async Task An_explicit_output_in_the_tree_leaves_no_temporary_file_beside_the_reportAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string directory = Path.Combine(repository.WorkDirectory, "out");

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory, "--output", "out/r.sarif"), Token);

        DepsAssert.Succeeded(run);
        Assert.Equal([Path.Combine(directory, "r.sarif")], Directory.GetFileSystemEntries(directory));
    }

    private static void AssertNoCrash(DepsRun run)
    {
        Assert.DoesNotContain("Unhandled exception", run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_output_through_an_alias_of_the_root_and_a_committed_link_is_refused_and_the_target_is_untouchedAsync()
    {
        RequireSymlinks();
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string target = Outside(repository);
        LinkInWork(repository, "artifacts", target);
        string alias = Path.Combine(repository.SideDirectory, "alias");
        _ = Directory.CreateSymbolicLink(alias, repository.WorkDirectory);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory, "--output", Path.Combine(alias, "artifacts", "x.sarif")), Token);

        AssertRefusedAndUntouched(run, target);
    }

    [Fact]
    public async Task An_output_through_a_link_outside_the_tree_that_points_at_a_link_in_the_tree_is_refusedAsync()
    {
        RequireSymlinks();
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string target = Outside(repository);
        string inTree = Path.Combine(repository.WorkDirectory, "artifacts");
        _ = Directory.CreateSymbolicLink(inTree, target);
        string into = Path.Combine(repository.SideDirectory, "into");
        _ = Directory.CreateSymbolicLink(into, inTree);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory, "--output", Path.Combine(into, "x.sarif")), Token);

        AssertRefusedAndUntouched(run, target);
    }

    [Fact]
    public async Task An_output_through_a_link_loop_above_the_tree_is_refused_without_a_crashAsync()
    {
        RequireSymlinks();
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string a = Path.Combine(repository.SideDirectory, "a");
        string b = Path.Combine(repository.SideDirectory, "b");
        _ = Directory.CreateSymbolicLink(a, b);
        _ = Directory.CreateSymbolicLink(b, a);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory, "--output", Path.Combine(a, "x.sarif")), Token);

        AssertRefused(run);
        AssertNoCrash(run);
    }

    [Fact]
    public async Task An_output_through_a_relative_link_outside_the_tree_to_a_link_in_the_tree_is_refused_and_the_target_is_untouchedAsync()
    {
        RequireSymlinks();
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string target = Outside(repository);
        LinkInWork(repository, "artifacts", target);
        string into = Path.Combine(repository.SideDirectory, "into");
        _ = Directory.CreateSymbolicLink(into, Path.Combine("..", "work", "artifacts"));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory, "--output", Path.Combine(into, "x.sarif")), Token);

        AssertRefusedAndUntouched(run, target);
    }

    [Fact]
    public async Task An_output_through_a_relative_link_that_enters_the_tree_and_leaves_it_again_is_written_outside_the_treeAsync()
    {
        RequireSymlinks();
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string inside = Path.Combine(repository.WorkDirectory, "docs");
        _ = Directory.CreateDirectory(inside);
        string outside = Path.Combine(repository.SideDirectory, "out");
        _ = Directory.CreateDirectory(outside);
        string into = Path.Combine(repository.SideDirectory, "into");
        _ = Directory.CreateSymbolicLink(into, Path.Combine("..", "work", "docs", "..", "..", "side", "out"));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory, "--output", Path.Combine(into, "x.sarif")), Token);

        DepsAssert.Succeeded(run);
        string written = Path.Combine(outside, "x.sarif");
        Assert.Equal("sy11a-deps", SarifDocument.Read(written).ToolName);
        Assert.Empty(Directory.GetFileSystemEntries(inside));
        Assert.False(File.Exists(Path.Combine(repository.WorkDirectory, "x.sarif")));
    }

    [Fact]
    public async Task An_artifacts_directory_that_cannot_be_entered_is_a_workspace_refusal_and_not_a_crashAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "file modes do not deny the owner here (Windows or a privileged user)");
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string artifacts = Path.Combine(repository.WorkDirectory, "artifacts");
        _ = Directory.CreateDirectory(artifacts);
        SetMode(artifacts, UnixFileMode.None);
        try
        {
            DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory), Token);

            AssertRefused(run);
            AssertNoCrash(run);
            Assert.Contains("Access to the path", run.Error, StringComparison.Ordinal);
        }
        finally
        {
            SetMode(artifacts, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // The mode of a path: a Unix concept, and a no-op on Windows.
    private static void SetMode(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.SetUnixFileMode(path, mode);
    }

    [Fact]
    public async Task An_output_through_an_alias_of_the_root_with_no_link_in_the_tree_is_writtenAsync()
    {
        RequireSymlinks();
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string alias = Path.Combine(repository.SideDirectory, "alias");
        _ = Directory.CreateSymbolicLink(alias, repository.WorkDirectory);
        string output = Path.Combine(alias, "out", "x.sarif");

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory, "--output", output), Token);

        DepsAssert.Succeeded(run);
        Assert.Contains("sarif: " + output, run.Output, StringComparison.Ordinal);
        string written = Path.Combine(repository.WorkDirectory, "out", "x.sarif");
        Assert.Equal("sy11a-deps", SarifDocument.Read(written).ToolName);
        Assert.Equal([written], Directory.GetFileSystemEntries(Path.GetDirectoryName(written)!));
    }

    [Fact]
    public async Task A_file_named_artifacts_leaves_no_stack_trace_on_stderrAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        await File.WriteAllTextAsync(Path.Combine(repository.WorkDirectory, "artifacts"), "tracked file", Token);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory), Token);

        AssertRefused(run);
        AssertNoCrash(run);
    }

    [Fact]
    public async Task The_short_output_option_moves_the_sarif_fileAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string output = Path.Combine(repository.SideDirectory, "short.sarif");

        DepsRun run = await InProcessDeps.RunAsync(FullCheckIn(repository.WorkDirectory, "-o", output), Token);

        DepsAssert.Succeeded(run);
        Assert.True(File.Exists(output), run.Describe());
        Assert.False(File.Exists(repository.DefaultSarif));
    }
}
