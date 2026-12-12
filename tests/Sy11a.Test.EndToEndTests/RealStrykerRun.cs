using System.Text.Json.Nodes;
using Sy11a.Lint.Tests;

namespace Sy11a.Test.EndToEndTests;

/// <summary>
/// One `sy11a-test mutate --affected --base origin/master` run with the real pinned dotnet-stryker on the small test
/// project of the gate repository, shared by the assertions of <see cref="MutateRealStrykerEndToEndTests"/>. The medium
/// and the large project are gone, so no Docker is needed. The change is one line of Lib: `Scale` gets a pair of
/// arithmetic no-ops, `+ 0 - 0`, that no test can tell apart (two surviving mutants on that line) next to the mutants
/// the three small tests do kill.
/// </summary>
public sealed class RealStrykerRun : IAsyncLifetime
{
    /// <summary>
    /// The one line the change touches (1-based): the body of `Scale`.
    /// </summary>
    internal const int ChangedLine = 7;

    internal const string ProductionFile = "src/Lib/Calculator.cs";

    private const string BaselineCalculator = """
        namespace Probe;

        public static class Calculator
        {
            public static int Add(int left, int right) => left + right;

            public static int Scale(int value) => value > 0 ? value * 2 : -1;
        }
        """;

    private const string ScaleTests = """
        namespace Probe.SmallTests;

        public sealed class ScaleTests
        {
            [Fact]
            public void Positive_values_are_doubled() => Assert.Equal(6, Calculator.Scale(3));

            [Fact]
            public void Zero_gives_minus_one() => Assert.Equal(-1, Calculator.Scale(0));

            [Fact]
            public void Negative_values_give_minus_one() => Assert.Equal(-1, Calculator.Scale(-5));
        }
        """;

    // Two modules, so the report has a module to score: the fixture's own namespaces and everything else (the
    // allow-everything manifest of the other scenarios, split in two).
    private const string Manifest = """
        version: 1
        modules:
          probe: ["Probe", "Probe.*"]
          platform: ["<global>", "*.*"]
        rules:
          - from: "*"
            to: [probe, platform]
            principle: fixture-allows-everything
        """;

    private readonly GateRepoFixture _repo;

    public RealStrykerRun(PackedPolicy policy) => _repo = new GateRepoFixture(policy);

    internal CheckRun Run { get; private set; } = null!;

    internal string Head { get; private set; } = string.Empty;

    internal string BaseSha { get; private set; } = string.Empty;

    internal string JsonPath => _repo.DefaultMutateJson;

    /// <summary>
    /// The `mutate.json` the run wrote.
    /// </summary>
    internal JsonNode Json { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await _repo.InitializeAsync();
        await _repo.ResetAsync();

        _repo.RemoveProject("Lib.MediumTests");
        _repo.RemoveProject("Lib.LargeTests");
        File.Delete(_repo.FullPath(GateRepoFixture.SmallTest));
        _repo.Write("src/Lib.SmallTests/ScaleTests.cs", ScaleTests);
        _repo.Write(GateRepoFixture.LibSource, BaselineCalculator);
        _repo.Write("architecture.yaml", Manifest);
        await _repo.CommitBaselineAsync();
        BaseSha = await Git.RunAsync(_repo.Root, "rev-parse", "HEAD");

        _repo.Replace(GateRepoFixture.LibSource, "value > 0 ? value * 2 : -1;", "value > 0 ? (value * 2) + 0 - 0 : -1;");
        await _repo.CommitChangeAsync();
        Head = await Git.RunAsync(_repo.Root, "rev-parse", "HEAD");

        Run = await ToolHarness.RunAsync(_repo.MutateToDefaultOutput(
            new Dictionary<string, string>(StringComparer.Ordinal),
            "--affected",
            "--base",
            "origin/master"));
        if (File.Exists(Run.SarifPath))
        {
            Json = JsonNode.Parse(await File.ReadAllTextAsync(Run.SarifPath, TestContext.Current.CancellationToken))!;
        }
    }

    public async ValueTask DisposeAsync() => await _repo.DisposeAsync();
}
