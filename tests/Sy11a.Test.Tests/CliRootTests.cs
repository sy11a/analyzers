using System.CommandLine;
using System.Reflection;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

[Collection(ConsoleCollection.Name)]
public sealed class CliRootTests
{
    // The command line parsed by the tool's own root command.
    private static ParseResult Parse(params string[] args) => CliRoot.Build().Parse(args);

    [Fact]
    public async Task Check_ExitsTwo_WhenFullAndAffectedAreCombinedAsync()
        => Assert.Equal(2, await Parse("check", "--full", "--affected").InvokeAsync(configuration: null, TestContext.Current.CancellationToken));

    [Fact]
    public async Task Check_ExitsTwo_WhenBaseIsGivenWithoutAffectedAsync()
        => Assert.Equal(2, await Parse("check", "--base", "origin/main").InvokeAsync(configuration: null, TestContext.Current.CancellationToken));

    // A --parallel value that is not a whole number of one or more is a usage refusal, like --tiers.
    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("many")]
    public async Task Check_ExitsTwo_WhenParallelIsNotAWholeNumberOfOneOrMoreAsync(string value)
        => Assert.Equal(2, await Parse("check", "--parallel", value).InvokeAsync(configuration: null, TestContext.Current.CancellationToken));

    // Minor 7 (#1284 review): a --memory-threshold value that is not a whole number of megabytes of one or more is a
    // usage refusal, like --parallel.
    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("lots")]
    [InlineData("6144MB")]
    public async Task Check_ExitsTwo_WhenMemoryThresholdIsNotAWholeNumberOfOneOrMoreAsync(string value)
        => Assert.Equal(2, await Parse("check", "--memory-threshold", value).InvokeAsync(configuration: null, TestContext.Current.CancellationToken));

    // Minor 7: the parser hands the override over as it was given: none without the option, the megabytes in bytes
    // with it, the default's own 6144 included.
    [Theory]
    [InlineData(null, null)]
    [InlineData("2048", 2048L * 1024 * 1024)]
    [InlineData("6144", 6144L * 1024 * 1024)]
    public async Task Check_HandsTheMemoryThresholdOverAsGivenAsync(string? value, long? expected)
        => Assert.Equal(expected, await ParsedMemoryThresholdAsync(value is null ? ["check"] : ["check", "--memory-threshold", value]));

    // Minor 7: an explicit 6144 wins over a project's own 2048: the plan carries it as the override.
    [Fact]
    public async Task Check_AnExplicitDefaultThresholdWinsOverAProjectsOwnAsync()
    {
        long? parsed = await ParsedMemoryThresholdAsync(["check", "--memory-threshold", "6144"]);
        TestProject project = TierFilterAndNoBuildTests.Project("L.Tests", "large") with { MemoryThresholdBytes = 2048L * 1024 * 1024 };

        TierRunPlan plan = TierRunPlan.Prepare([project], new CheckRunOptions(Tiers: null, NoBuild: false, MemoryThresholdOverride: parsed));

        Assert.Equal(TestMemoryGuard.DefaultThresholdBytes, plan.MemoryThresholdOverride);
    }

    // The memory threshold the check command's option parsing hands over for this command line (it is not run).
    private static async Task<long?> ParsedMemoryThresholdAsync(string[] args)
    {
        ParseResult parsed = Parse(args);
        Assert.Empty(parsed.Errors);
        Option<string?> option = Assert.IsType<Option<string?>>(
            Assert.Single(parsed.CommandResult.Command.Options, static o => o.Name is "--memory-threshold"));
        object? task = typeof(CliRoot).GetMethod("ParseCheckOptionsAsync", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(
            null, ["sy11a-test", parsed, null, null, option]);
        (int? refusal, _, _, long? thresholdBytes) = await (Task<(int?, TestTierFilter?, int, long?)>)task!;
        Assert.Null(refusal);
        return thresholdBytes;
    }
}
