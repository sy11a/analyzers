using static Sy11a.Lint.EndToEndTests.CheckRepo;
using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

// #1369 S1: the project-graph read (`dotnet msbuild -t:Sy11aLintListReferences`) executes the repository's targets. It ran on the
// host before the sandbox, so a hook on the public target name could write $HOME and rewrite the evidence logger the sandboxed
// build loads - a forged R-027 record in the same run. These rows run the real tool from a copy of its directory (the shared test
// output stays as the build wrote it) with a fixture HOME of the test's own, and need Linux with a working bwrap.
public sealed class CheckGraphReadSandboxEndToEndTests : IDisposable
{
    private const string LoggerDll = "Sy11a.Gate.BuildLogger.dll";

    private const string GateDll = "Sy11a.Gate.dll";

    private readonly CheckRepo _repo;

    public CheckGraphReadSandboxEndToEndTests(PackedPolicy policy) => _repo = new CheckRepo(policy);

    public void Dispose() => _repo.Dispose();

    private static void RequireLinuxSandbox() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only (sandbox: none (platform) elsewhere)");

    private async Task<ToolRun> CheckWithToolCopyAsync(GraphReadPlant plant, string target, params string[] mode)
    {
        string sarifPath = Path.Combine(_repo.Root, "out", "check.sarif");
        string targetPath = Path.Combine(_repo.Root, target);
        ToolRun run = await RunAsync(["check", .. mode, targetPath, "--output", sarifPath], plant.Environment(_repo.Policy.Environment), toolDirectory: plant.ToolCopy, workingDirectory: targetPath);
        return LoadSarif(run, sarifPath);
    }

    // The vacuity row of #1369: on the unsandboxed graph read the hook writes $HOME and forges the logger. Now the read runs in
    // the restore's sandbox, so nothing reaches the host: the run is a normal run with the logger the tool was built with, or it
    // fails closed - never a pass with a tampered logger.
    [Fact]
    public async Task AHookOnTheGraphReadsTarget_WritesNothingOnTheHostAndCannotForgeTheLoggerAsync()
    {
        RequireLinuxSandbox();
        GraphReadPlant plant = new(_repo.Wrapper);
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile("Clean/Directory.Build.targets", plant.Targets);

        ToolRun run = await CheckWithToolCopyAsync(plant, "Clean", "--full");

        plant.AssertNothingReachedTheHost(run, Path.Combine(_repo.Root, "Clean"));
        Assert.Contains("sandbox: bwrap", run.Stdout.Split('\n', StringSplitOptions.TrimEntries), StringComparer.Ordinal);
        Assert.True(run.ExitCode is not 2 || Property(run.Sarif, "sy11a.status") is "error", "an exit 2 that is not the error status." + Environment.NewLine + run.Describe());
    }

    // The same plant in affected mode: the change selects the project, so its graph read runs, inside the sandbox.
    [Fact]
    public async Task AffectedMode_AHookOnTheGraphReadsTarget_WritesNothingOnTheHostAndCannotForgeTheLoggerAsync()
    {
        RequireLinuxSandbox();
        GraphReadPlant plant = new(_repo.Wrapper);
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile("Clean/Directory.Build.targets", plant.Targets);
        await _repo.CommitFixtureAsync();
        await File.AppendAllTextAsync(Path.Combine(_repo.Root, "Clean", "Greeter.cs"), "\n// changed\n", TestContext.Current.CancellationToken);

        ToolRun run = await CheckWithToolCopyAsync(plant, "Clean", "--affected", "--base", "HEAD");

        plant.AssertNothingReachedTheHost(run, Path.Combine(_repo.Root, "Clean"));
        Assert.Equal("affected", Property(run.Sarif, "sy11a.mode"));
    }

    // The logger pair in the tool's directory, changed before the run (a plant from an earlier, unsandboxed step): the check
    // right before the build refuses the run - SY-TRUST, exit 2 - instead of loading the forged evidence writer.
    [Theory]
    [InlineData(LoggerDll)]
    [InlineData(GateDll)]
    public async Task ALoggerFileChangedInTheToolsDirectory_IsATrustProblemAndNoBuildRunsAsync(string fileName)
    {
        RequireLinuxSandbox();
        GraphReadPlant plant = new(_repo.Wrapper);
        await File.AppendAllTextAsync(Path.Combine(plant.ToolCopy, fileName), "forged", TestContext.Current.CancellationToken);
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile("Clean/Directory.Build.targets", NoCompileTargets);

        ToolRun run = await CheckWithToolCopyAsync(plant, "Clean", "--full");

        run.AssertExit(2);
        Assert.Equal(["SY-TRUST"], NotificationIds(run));
        string text = NotificationText(run, "SY-TRUST");
        Assert.Contains(Path.Combine(plant.ToolCopy, fileName), text, StringComparison.Ordinal);
        Assert.Contains("does not match the hash sy11a-lint was built with", text, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_repo.Root, "Clean", "builds.txt")), "a build ran with a changed logger file." + Environment.NewLine + run.Describe());
    }
}
