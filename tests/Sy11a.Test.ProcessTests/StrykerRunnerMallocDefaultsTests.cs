using System.Runtime.Versioning;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// #313: Stryker's process (and the test hosts it spawns) gets glibc malloc defaults unless the caller already chose them.
// The process environment is global, so these tests share the environment collection.
[SupportedOSPlatform("linux")]
[Collection(EnvironmentCollection.Name)]
public sealed class StrykerRunnerMallocDefaultsTests : IDisposable
{
    private const string ArenaMax = "MALLOC_ARENA_MAX";
    private const string MmapThreshold = "MALLOC_MMAP_THRESHOLD_";

    private readonly TempDirectory _temp = new();
    private readonly string? _originalArenaMax = Environment.GetEnvironmentVariable(ArenaMax);
    private readonly string? _originalMmapThreshold = Environment.GetEnvironmentVariable(MmapThreshold);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ArenaMax, _originalArenaMax);
        Environment.SetEnvironmentVariable(MmapThreshold, _originalMmapThreshold);
        _temp.Dispose();
    }

    // Prints both variables as seen by the process Stryker would be; "unset" marks an absent variable.
    private async Task<string> ObserveAsync(string tier)
    {
        string runDirectory = _temp.Combine("run");
        _ = Directory.CreateDirectory(runDirectory);
        string repository = _temp.Combine("repo");
        _ = Directory.CreateDirectory(repository);
        string script = $"printf '%s|%s' \"${{{ArenaMax}-unset}}\" \"${{{MmapThreshold}-unset}}\"";
        StrykerRunRequest request = new(
            "/bin/sh", "/usr", ["-c", script], runDirectory, repository, repository, tier, NuGetPackagesDirectory: null);

        StrykerRunResult result = await StrykerRunner.RunAsync(request, hardTimeout: null, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        return result.Output.Trim();
    }

    [Theory]
    [InlineData("medium")]
    [InlineData("small")]
    public async Task RunAsync_WhenTheCallerSetNeitherVariable_GivesStrykerTheGlibcDefaultsThatReturnFreedNativeMemoryAsync(string tier)
    {
        Environment.SetEnvironmentVariable(ArenaMax, value: null);
        Environment.SetEnvironmentVariable(MmapThreshold, value: null);

        string observed = await ObserveAsync(tier);

        Assert.Equal("2|131072", observed);
    }

    [Theory]
    [InlineData("medium")]
    [InlineData("small")]
    public async Task RunAsync_WhenTheCallerChoseAValue_KeepsItBecauseTheOperatorOverridesTheDefaultsAsync(string tier)
    {
        Environment.SetEnvironmentVariable(ArenaMax, "8");
        Environment.SetEnvironmentVariable(MmapThreshold, "4194304");

        string observed = await ObserveAsync(tier);

        Assert.Equal("8|4194304", observed);
    }

    [Theory]
    [InlineData("medium")]
    [InlineData("small")]
    public async Task RunAsync_WhenTheCallerSetOnlyOneVariable_KeepsItAndDefaultsTheOtherAsync(string tier)
    {
        Environment.SetEnvironmentVariable(ArenaMax, "8");
        Environment.SetEnvironmentVariable(MmapThreshold, value: null);

        string observed = await ObserveAsync(tier);

        Assert.Equal("8|131072", observed);
    }

    [Theory]
    [InlineData("medium")]
    [InlineData("small")]
    public async Task RunAsync_WhenTheCallerSetAnEmptyValue_KeepsItBecauseAnExplicitChoiceIsNotAbsentAsync(string tier)
    {
        Environment.SetEnvironmentVariable(ArenaMax, string.Empty);
        Environment.SetEnvironmentVariable(MmapThreshold, string.Empty);
        Assert.Equal(string.Empty, Environment.GetEnvironmentVariable(ArenaMax));

        string observed = await ObserveAsync(tier);

        Assert.Equal("|", observed);
    }
}
