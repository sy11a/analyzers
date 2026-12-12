namespace Sy11a.Lint.EndToEndTests;

// #1369 S1, profile mode: `check --changed` loads the expected projects through the same graph read, planned from the profile
// request. A hook on the graph read's target in the repository under check writes nothing on the host and cannot forge the
// evidence logger of the tool copy the run uses. The run also proves the profile request carries the inject props' hash: the
// gate-files check refuses a props file the request names without one (SY-TRUST), so a run that reaches its report did not.
public sealed class ProfileGraphReadSandboxEndToEndTests : IClassFixture<ProfileRepoFixture>, IAsyncLifetime
{
    private readonly ProfileRepoFixture _repo;

    public ProfileGraphReadSandboxEndToEndTests(ProfileRepoFixture repo) => _repo = repo;

    public async ValueTask InitializeAsync() => await _repo.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task CheckChanged_AHookOnTheGraphReadsTarget_WritesNothingOnTheHostAndCannotForgeTheLoggerAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only (sandbox: none (platform) elsewhere)");
        string wrapper = Path.Combine(E2eRoot.Path, "sy11a-lint-plant-" + Guid.NewGuid().ToString("N"));
        try
        {
            GraphReadPlant plant = new(wrapper);
            _repo.Write("App/Directory.Build.targets", plant.Targets);

            // The plant's own HOME holds the run's workspace (#1447).
            ToolRun run = await ToolHarness.RunAsync(
                ["check", "--changed", "--workspace", _repo.WorkspaceUnder(plant.Home)], plant.Environment(_repo.ToolEnvironment()), plant.ToolCopy);

            plant.AssertNothingReachedTheHost(run, _repo.FullPath("App"));
            string report = Assert.Single(run.Stdout.Split('\n', StringSplitOptions.TrimEntries), line => line.StartsWith("report: ", StringComparison.Ordinal));
            string text = await File.ReadAllTextAsync(report["report: ".Length..], TestContext.Current.CancellationToken);
            Assert.DoesNotContain("SY-TRUST", text + run.Stdout + run.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(wrapper, recursive: true);
        }
    }
}
