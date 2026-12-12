using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The `mutate` option contract (R-090) and the `--full` missing-target handling (R-093), through the parsed command
// line. Every case here stops before any process starts; the target-shape cases (SY-GRAPH) reach `git rev-parse` and
// live in the end-to-end tests.
[Collection(ConsoleCollection.Name)]
public sealed class MutateOptionsTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static async Task<(int ExitCode, string Stderr)> InvokeAsync(params string[] args)
    {
        (int exitCode, string stderr) = await StderrCapture.RunAsync(
            async () => await CliRoot.Build().Parse(args).InvokeAsync(configuration: null, TestContext.Current.CancellationToken));
        return (exitCode, stderr);
    }

    [Fact]
    public async Task Mutate_WithoutAffectedOrFull_ExitsTwoAsync()
    {
        (int exitCode, string stderr) = await InvokeAsync("mutate");

        Assert.Equal(2, exitCode);
        Assert.Contains("sy11a-test: one of --affected or --full is required", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mutate_AffectedAndFullCombined_ExitsTwoAsync()
    {
        (int exitCode, string stderr) = await InvokeAsync("mutate", "--affected", "--full");

        Assert.Equal(2, exitCode);
        Assert.Contains("cannot be combined", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mutate_FullWithBase_ExitsTwoAsync()
    {
        (int exitCode, string stderr) = await InvokeAsync("mutate", "--full", "--base", "x");

        Assert.Equal(2, exitCode);
        Assert.Contains("--base needs --affected", stderr, StringComparison.Ordinal);
    }

    // #569: on master `--shard` is an unknown option (exit 1), so these cases fail there.
    [Fact]
    public async Task Mutate_AffectedWithShard_ExitsTwoAsync()
    {
        (int exitCode, string stderr) = await InvokeAsync("mutate", "--affected", "--shard", "1/2");

        Assert.Equal(2, exitCode);
        Assert.Equal("sy11a-test: --shard needs --full" + Environment.NewLine, stderr);
    }

    // Without `--affected` or `--full` the missing mode is reported first, as for `--base`.
    [Fact]
    public async Task Mutate_ShardWithoutAMode_ExitsTwoAsync()
    {
        (int exitCode, string stderr) = await InvokeAsync("mutate", "--shard", "1/2");

        Assert.Equal(2, exitCode);
        Assert.Equal("sy11a-test: one of --affected or --full is required" + Environment.NewLine, stderr);
    }

    [Theory]
    [InlineData("0/3")]
    [InlineData("4/3")]
    [InlineData("x")]
    [InlineData("1/3/5")]
    public async Task MutateFull_InvalidShard_ExitsTwoAsync(string value)
    {
        (int exitCode, string stderr) = await InvokeAsync("mutate", "--full", "--shard", value, _temp.Combine("missing", "App.slnx"));

        Assert.Equal(2, exitCode);
        Assert.Equal($"sy11a-test: --shard must be <i>/<n> with 1 <= i <= n, got '{value}'" + Environment.NewLine, stderr);
    }

    // A valid shard passes the option check: the run goes on and stops at the missing target.
    [Fact]
    public async Task MutateFull_ValidShard_PassesTheOptionCheckAsync()
    {
        string target = _temp.Combine("missing", "App.slnx");

        Assert.Equal(
            (2, $"sy11a-test: target not found: {target}{Environment.NewLine}"),
            await InvokeAsync("mutate", "--full", "--shard", "2/3", target));
    }

    [Fact]
    public async Task MutateFull_TargetNotFound_ExitsTwoAsync()
    {
        (int exitCode, string stderr) = await InvokeAsync("mutate", "--full", _temp.Combine("missing", "App.slnx"));

        Assert.Equal(2, exitCode);
        Assert.Contains("sy11a-test: target not found", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mutate_AffectedWithTimeBudget_ExitsTwoAsync()
    {
        (int exitCode, string stderr) = await InvokeAsync("mutate", "--affected", "--time-budget", "30");

        Assert.Equal(2, exitCode);
        Assert.Equal("sy11a-test: --time-budget needs --full" + Environment.NewLine, stderr);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1.5")]
    [InlineData("soon")]
    public async Task MutateFull_InvalidTimeBudget_ExitsTwoAsync(string value)
    {
        (int exitCode, string stderr) = await InvokeAsync("mutate", "--full", "--time-budget", value, _temp.Combine("missing", "App.slnx"));

        Assert.Equal(2, exitCode);
        Assert.Equal($"sy11a-test: --time-budget must be a whole number of minutes, one or more, got '{value}'" + Environment.NewLine, stderr);
    }
}
