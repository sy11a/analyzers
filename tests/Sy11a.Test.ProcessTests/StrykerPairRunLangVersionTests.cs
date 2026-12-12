using System.Runtime.Versioning;
using System.Text.Json;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// #1541: the production project's resolved LangVersion reaches the <c>language-version</c> key of the Stryker config that
/// the pair run writes. A fake Stryker executable stands in for the tool (medium tier: no sandbox, the script runs
/// directly); it answers with an empty mutation report, and the config file the run left in the temp root is read back.
/// Covers the shared <c>--full</c> path of the pair iteration (<c>IteratePairsAsync</c> to <c>RunOnePairStepAsync</c> to
/// <c>StrykerPairRun.RunAsync</c> to <c>StrykerConfig.Write</c>) and <c>StrykerPairRun.RunAsync</c> itself.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class StrykerPairRunLangVersionTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    private string TempRoot => _temp.Combine("tmp");

    public void Dispose() => _temp.Dispose();

    // The fake Stryker: `--config-file <config> --output <out> --skip-version-check`; it writes the report where the run
    // reads it and exits 0.
    private MutateCommand.StrykerInstall FakeStryker()
    {
        string path = _temp.WriteFile("fake-stryker", "#!/bin/sh\nmkdir -p \"$4/reports\"\necho '{\"files\":{}}' > \"$4/reports/mutation-report.json\"\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new MutateCommand.StrykerInstall(path, _temp.Path);
    }

    private TestProject MediumTest(string name)
    {
        Assert.True(TierLimits.TryGet("medium", out TestTierLimit limit));
        string directory = Directory.CreateDirectory(_temp.Combine("tests", name)).FullName;
        return new TestProject(name, Path.Combine(directory, name + ".csproj"), $"tests/{name}/{name}.csproj", "/x.dll", limit);
    }

    private string ProductionPath(string name) => _temp.Combine("src", name, name + ".csproj");

    // The `stryker-config` object of every config the runs wrote, by the project file name it names.
    private Dictionary<string, JsonElement> ConfigsByProject()
    {
        Dictionary<string, JsonElement> configs = [with(StringComparer.Ordinal)];
        foreach (string file in Directory.EnumerateFiles(Path.Combine(TempRoot, "stryker"), "stryker-config.json", SearchOption.AllDirectories))
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(file));
            JsonElement config = document.RootElement.GetProperty("stryker-config").Clone();
            configs.Add(config.GetProperty("project").GetString()!, config);
        }

        return configs;
    }

    private static string? LanguageVersionOf(JsonElement config)
        => config.TryGetProperty("language-version", out JsonElement value) ? value.GetString() : null;

    [Theory]
    [InlineData("latest", "preview")]
    [InlineData("13.0", "CSharp13")]
    public async Task RunAsync_WithALanguageVersion_WritesItIntoTheConfigOfTheRunAsync(string languageVersion, string expected)
    {
        MutateCommand.StrykerInstall install = FakeStryker();

        MutateCommand.PairOutcome outcome = await StrykerPairRun.RunAsync(
            MediumTest("A.Tests"), ProductionPath("Lib"), [], hardTimeout: null,
            _temp.Path, install.ExecutablePath, install.VersionDirectory, TempRoot,
            TestContext.Current.CancellationToken, languageVersion);

        Assert.Equal(MutateCommand.PairOutcomeKind.Run, outcome.Kind);
        Assert.Equal(expected, LanguageVersionOf(ConfigsByProject()["Lib.csproj"]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task RunAsync_WithoutALanguageVersion_WritesNoLanguageVersionKeyAsync(string? languageVersion)
    {
        MutateCommand.StrykerInstall install = FakeStryker();

        MutateCommand.PairOutcome outcome = await StrykerPairRun.RunAsync(
            MediumTest("A.Tests"), ProductionPath("Lib"), [], hardTimeout: null,
            _temp.Path, install.ExecutablePath, install.VersionDirectory, TempRoot,
            TestContext.Current.CancellationToken, languageVersion);

        Assert.Equal(MutateCommand.PairOutcomeKind.Run, outcome.Kind);
        Assert.Null(LanguageVersionOf(ConfigsByProject()["Lib.csproj"]));
    }

    [Fact]
    public async Task RunAsync_WithoutTheParameter_WritesNoLanguageVersionKeyAsync()
    {
        MutateCommand.StrykerInstall install = FakeStryker();

        MutateCommand.PairOutcome outcome = await StrykerPairRun.RunAsync(
            MediumTest("A.Tests"), ProductionPath("Lib"), [], hardTimeout: null,
            _temp.Path, install.ExecutablePath, install.VersionDirectory, TempRoot,
            TestContext.Current.CancellationToken);

        Assert.Equal(MutateCommand.PairOutcomeKind.Run, outcome.Kind);
        Assert.Null(LanguageVersionOf(ConfigsByProject()["Lib.csproj"]));
    }

    // The full plan: each pair's config carries the version `langVersionOf` gives for ITS production project.
    [Fact]
    public async Task IteratePairs_FullPlan_WritesEachPairsLanguageVersionIntoItsConfigAsync()
    {
        MutateCommand.StrykerInstall install = FakeStryker();
        TestProject test = MediumTest("A.Tests");
        string prodX = ProductionPath("ProdX");
        string prodY = ProductionPath("ProdY");
        string prodZ = ProductionPath("ProdZ");
        Dictionary<string, string> versions = new(StringComparer.Ordinal) { [prodX] = "latest", [prodY] = "12.0", [prodZ] = string.Empty };
        List<string> asked = [];

        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            [(test, prodX), (test, prodY), (test, prodZ)],
            install,
            MutateCommand.PairRunPlan.Full(),
            _temp.Path,
            TempRoot,
            TimeProvider.System,
            timeBudget: null,
            budgetStarted: null,
            TestContext.Current.CancellationToken,
            langVersionOf: production =>
            {
                asked.Add(production);
                return versions[production];
            });

        Assert.False(iteration.ToolFailure);
        Assert.Equal(3, iteration.FinishedPairs);
        Assert.Equal([prodX, prodY, prodZ], asked, StringComparer.Ordinal);
        Dictionary<string, JsonElement> configs = ConfigsByProject();
        Assert.Equal("preview", LanguageVersionOf(configs["ProdX.csproj"]));
        Assert.Equal("CSharp12", LanguageVersionOf(configs["ProdY.csproj"]));
        Assert.Null(LanguageVersionOf(configs["ProdZ.csproj"]));
    }

    [Fact]
    public async Task IteratePairs_FullPlan_WithoutALangVersionOf_WritesNoLanguageVersionKeyAsync()
    {
        MutateCommand.StrykerInstall install = FakeStryker();

        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            [(MediumTest("A.Tests"), ProductionPath("ProdX"))],
            install,
            MutateCommand.PairRunPlan.Full(),
            _temp.Path,
            TempRoot,
            TimeProvider.System,
            timeBudget: null,
            budgetStarted: null,
            TestContext.Current.CancellationToken);

        Assert.False(iteration.ToolFailure);
        Assert.Equal(1, iteration.FinishedPairs);
        Assert.Null(LanguageVersionOf(ConfigsByProject()["ProdX.csproj"]));
    }
}
