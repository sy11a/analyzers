namespace Sy11a.Lint.Tests;

/// <summary>
/// The option combinations of profile mode, through the real process: each broken one is exit 2 and one stderr line,
/// before any workspace is read or anything is built.
/// </summary>
public sealed class ProfileCliValidationTests
{
    public static TheoryData<string, string> BrokenCombinations
    {
        get
        {
            return new()
            {
                { "--changed", "--changed needs --workspace" },
                { "--workspace ws", "--workspace needs --changed or --census" },
                { "--changed --workspace ws --full", "--changed cannot be combined with --full" },
                { "--changed --workspace ws --affected", "--changed cannot be combined with --affected" },
                { "--changed --workspace ws SomeTarget", "--changed cannot be combined with a target" },
                { "--base main", "--base needs --affected or --changed" },
            };
        }
    }

    [Theory]
    [MemberData(nameof(BrokenCombinations))]
    public async Task BrokenOptionCombination_IsExitTwoWithAMessageAsync(string options, string message)
    {
        ToolRun run = await ToolHarness.RunAsync(["check", .. options.Split(' ')]);

        run.AssertExit(2);
        Assert.Contains(message, run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("report:", run.Stdout, StringComparison.Ordinal);
    }
}
