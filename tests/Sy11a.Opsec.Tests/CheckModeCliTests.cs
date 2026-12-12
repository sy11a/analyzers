namespace Sy11a.Opsec.Tests;

/// <summary>
/// <c>sy11a-opsec check</c> against a real repository (case 0013 R-002, R-003, R-005): the two modes and their exit codes,
/// the usage errors, a target outside every work tree, and the index blob as the content in both modes - never the
/// working-tree file.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class CheckModeCliTests
{
    private const string Hit = "zzqvendor";

    // The installed tool, as a child process: the exit code and the streams a caller of the tool sees (R-005). The other rows
    // run the same entry in this process.
    [Theory]
    [InlineData("clean\n", "--full", 0)]
    [InlineData("a zzqvendor line\n", "--full", 1)]
    [InlineData("clean\n", "--staged --full", 2)]
    public async Task The_installed_tool_answers_the_exit_code_and_the_REFUSE_lines_on_its_own_streamsAsync(string content, string modes, int exit)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);
        await fixture.CommitAsync(("a.txt", content));

        OpsecRun run = await OpsecTool.RunChildAsync(fixture.Repository, fixture.ListPath, ["check", .. modes.Split(' ')]);

        Assert.True(run.ExitCode == exit, run.Describe());
        Assert.Equal(exit is 0 ? 0 : 1, run.RefuseLines.Count);
        Assert.EndsWith("sarif: " + fixture.DefaultSarif, run.Output.TrimEnd(), StringComparison.Ordinal);
        // A scanned run (exit 0 or 1) prints the header; a refused command line scans nothing and prints none.
        Assert.Equal(exit is not 2, run.Output.Contains("scanned: 2 files" + Environment.NewLine, StringComparison.Ordinal));
        Assert.Equal(exit is 1 ? 1 : 0, new OpsecResult(run, fixture.DefaultSarif).Sarif.Results.Count);
    }

    [Fact]
    public async Task Staged_with_nothing_staged_exits_0_even_when_a_committed_file_holds_a_hitAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);
        await fixture.CommitAsync(("old.txt", "an old zzqvendor line\n"));

        OpsecResult result = await fixture.CheckAsync(0, "check", "--staged");

        result.AssertClean("mode: staged", "scanned: 0 files");
    }

    [Fact]
    public async Task Staged_with_a_staged_hit_exits_1_and_scans_only_the_staged_pathsAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);
        await fixture.CommitAsync(("old.txt", "an old zzqvendor line\n"));
        await fixture.StageAsync("new.txt", "a new zzqvendor line\n");

        OpsecResult result = await fixture.CheckAsync(1, "check", "--staged");

        Assert.Equal(("new.txt", 1, 7, "protected identifier (list entry 1)"), result.SingleHit());
        result.AssertHeader("scanned: 1 file");
    }

    [Fact]
    public async Task Staged_scans_a_modified_and_a_renamed_path_but_not_a_deleted_oneAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);
        await fixture.CommitAsync(("keep.txt", "clean\n"), ("move.txt", "zzqvendor moved\n"), ("gone.txt", "zzqvendor gone\n"));
        await fixture.StageAsync("keep.txt", "clean\nnow zzqvendor\n");
        await fixture.GitAsync("mv", "move.txt", "moved.txt");
        await fixture.GitAsync("rm", "--quiet", "gone.txt");

        OpsecResult result = await fixture.CheckAsync(1, "check", "--staged");

        Assert.Equal(["keep.txt", "moved.txt"], result.HitFiles, StringComparer.Ordinal);
    }

    [Theory]
    // FAILING UNTIL FIXED (known): ScanLoad's staged listing uses --diff-filter=ACMR, which leaves out a type change (T), so
    // a tracked file staged as a symbolic link - or a link staged as a file - is never scanned. The fix lists all but
    // deletions (--diff-filter=d).
    [InlineData(true, 10)]
    [InlineData(false, 3)]
    public async Task Staged_scans_a_path_whose_type_changed_between_file_and_symbolic_linkAsync(bool toLink, int column)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fixture creates a POSIX symbolic link");
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);
        if (toLink)
        {
            await fixture.CommitAsync(("entry", "clean\n"));
        }
        else
        {
            _ = File.CreateSymbolicLink(fixture.FullPath("entry"), "README.md");
            await fixture.CommitAllAsync();
        }

        File.Delete(fixture.FullPath("entry"));
        if (toLink)
        {
            _ = File.CreateSymbolicLink(fixture.FullPath("entry"), "releases/zzqvendor-build");
        }
        else
        {
            fixture.Write("entry", "a zzqvendor line\n");
        }

        await fixture.GitAsync("add", "--", "entry");

        OpsecResult result = await fixture.CheckAsync(1, "check", "--staged");

        Assert.Equal(("entry", 1, column, "protected identifier (list entry 1)"), result.SingleHit());
    }

    [Theory]
    [InlineData("--staged")]
    [InlineData("--full")]
    public async Task The_index_blob_is_scanned_not_the_working_tree_fileAsync(string mode)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);
        await fixture.StageAsync("staged.txt", "the zzqvendor line\n");
        // The working tree is cleaned after the stage: the blob in the index still holds the hit.
        fixture.Write("staged.txt", "a clean line\n");

        OpsecResult result = await fixture.CheckAsync(1, "check", mode);

        Assert.Equal(("staged.txt", 1, 5, "protected identifier (list entry 1)"), result.SingleHit());
    }

    [Theory]
    [InlineData("--staged")]
    [InlineData("--full")]
    public async Task A_hit_only_in_the_working_tree_is_not_scannedAsync(string mode)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);
        await fixture.CommitAsync(("tracked.txt", "a clean line\n"));
        fixture.Write("tracked.txt", "an unstaged zzqvendor line\n");
        fixture.Write("untracked.txt", "an untracked zzqvendor line\n");

        OpsecResult result = await fixture.CheckAsync(0, "check", mode);

        result.AssertClean();
    }

    [Theory]
    [InlineData("check", "exactly one of --staged and --full")]
    [InlineData("check --staged --full", "exactly one of --staged and --full")]
    [InlineData("check --full --bogus", "usage error")]
    [InlineData("check --full . --bogus", "usage error: the command line was refused")]
    public async Task A_command_line_without_exactly_one_mode_or_with_an_unknown_option_exits_2_with_SYO_USAGEAsync(string commandLine, string reason)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);

        OpsecResult result = await fixture.CheckAsync(2, commandLine.Split(' '));

        result.AssertRefused("SYO-USAGE", reason);
    }

    [Fact]
    public async Task An_option_shaped_target_is_never_looked_up_as_a_pathAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);

        OpsecResult result = await fixture.CheckAsync(2, "check", "--full", "--bogus");

        Assert.DoesNotContain("SYO-NOREPO", result.Run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("the target does not exist", result.Run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_command_line_that_names_no_command_exits_2_without_a_reportAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);

        _ = await fixture.CheckAsync(2, "--bogus");

        Assert.False(File.Exists(fixture.DefaultSarif));
    }

    [Fact]
    public async Task A_run_outside_every_work_tree_exits_2_with_SYO_NOREPOAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);
        string output = Path.Combine(fixture.SideDirectory, "norepo.sarif");

        OpsecRun run = await OpsecTool.RunAsync(fixture.SideDirectory, fixture.ListPath, "check", "--full", "--output", output);

        Assert.True(run.ExitCode is 2, run.Describe());
        new OpsecResult(run, output).AssertRefused("SYO-NOREPO", "not a git work tree");
    }

    [Fact]
    public async Task A_target_that_does_not_exist_exits_2_with_SYO_NOREPOAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);

        // A target that is no work tree names no root, so no default report is written (#879): the report goes to --output.
        string output = Path.Combine(fixture.SideDirectory, "absent.sarif");

        OpsecResult result = await fixture.CheckAsync(2, "check", "--full", Path.Combine(fixture.SideDirectory, "absent"), "--output", output);

        Assert.False(File.Exists(fixture.DefaultSarif));
        (result with { SarifPath = output }).AssertRefused("SYO-NOREPO", "not a git work tree: the target does not exist");
    }

    [Fact]
    public async Task A_target_no_path_can_hold_exits_2_with_SYO_NOREPO_and_the_paths_it_shows_maskedAsync()
    {
        // M4 of the review of #1300/#1305: the resolver's own failure is a refusal like a missing target, and the run that
        // carries it loads the list for the mask before it shows a path - the `sarif:` line of a report under a directory
        // named after a fragment.
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);
        string output = Path.Combine(fixture.SideDirectory, Hit + "-out", "unresolvable.sarif");

        OpsecRun run = await OpsecTool.RunAsync(fixture.Repository, fixture.ListPath, "check", "--full", Hit + "\0target", "--output", output);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.False(File.Exists(fixture.DefaultSarif));
        new OpsecResult(run, output).AssertRefused("SYO-NOREPO", "not a git work tree: the target cannot be resolved (");
        Assert.EndsWith("sarif: " + Path.Combine(fixture.SideDirectory, "***-out", "unresolvable.sarif"), run.Output.TrimEnd(), StringComparison.Ordinal);
        Assert.DoesNotContain(Hit, run.Output + run.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("deep/inner")]
    // A target that names a file scans the repository of its directory.
    [InlineData("deep/inner/a.txt")]
    public async Task A_target_inside_the_work_tree_scans_the_whole_repositoryAsync(string target)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);
        await fixture.CommitAsync(("deep/inner/a.txt", "clean\n"), ("top.txt", "zzqvendor\n"));

        OpsecRun run = await OpsecTool.RunAsync(fixture.SideDirectory, fixture.ListPath, "check", "--full", fixture.FullPath(target));

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Equal("top.txt", new OpsecResult(run, fixture.DefaultSarif).SingleHit().Uri);
    }

    [Fact]
    public async Task The_output_option_names_where_the_report_goesAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);
        string output = Path.Combine(fixture.SideDirectory, "out", "opsec.sarif");

        OpsecResult result = await fixture.CheckAsync(0, "check", "--full", "--output", output);

        Assert.True(File.Exists(output));
        Assert.False(File.Exists(fixture.DefaultSarif));
        Assert.EndsWith("sarif: " + output, result.Run.Output.TrimEnd(), StringComparison.Ordinal);
    }
}
