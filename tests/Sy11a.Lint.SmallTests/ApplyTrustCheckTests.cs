using Sy11a.Lint.Cli;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The trust exit of check (#459): no SY-TRUST message keeps the dispatch's exit code; a message is reported on the error
/// writer and turns the run into "could not check" (exit 2).
/// </summary>
public sealed class ApplyTrustCheckTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task WithoutATrustMessage_TheExitCodeIsUnchangedAndNothingIsWrittenAsync(int exitCode)
    {
        await using StringWriter error = new();

        int result = await CheckCommand.ApplyTrustCheckAsync(exitCode, trustMessage: null, error);

        Assert.Equal(exitCode, result);
        Assert.Empty(error.ToString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task WithATrustMessage_ItReturnsTwoAndWritesTheTrustAndCouldNotCheckLinesAsync(int exitCode)
    {
        await using StringWriter error = new();

        int result = await CheckCommand.ApplyTrustCheckAsync(exitCode, "the per-run copy changed", error);

        Assert.Equal(2, result);
        string[] lines = error.ToString().Split(Environment.NewLine);
        Assert.Equal(["SY-TRUST: the per-run copy changed", "sy11a-lint: could not check", string.Empty], lines);
    }
}
