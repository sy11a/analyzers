using Sy11a.Arch.Cli;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// #1388: <see cref="CheckReportBuilder.GitFailureReport"/> reports a failed git read of the affected mode under SY-GIT,
/// and one the sandbox refused (the diff's temp root under the repository) under SY-SANDBOX, with the message as raised.
/// </summary>
public sealed class GitFailureReportTests
{
    [Theory]
    [InlineData("SY-SANDBOX", "SY-SANDBOX")]
    [InlineData("SY-GRAPH", "SY-GIT")]
    public void AFailedGitRead_IsReportedUnderTheSandboxIdOnlyForASandboxRefusal(string ruleId, string expected)
    {
        CheckReport report = CheckReportBuilder.GitFailureReport(new AffectedException("the read failed", ruleId));

        Assert.Equal(CheckStatus.Error, report.Status);
        Assert.Equal("affected", report.Run?.Mode);
        ToolProblem problem = Assert.Single(report.Problems);
        Assert.Equal((expected, "the read failed"), (problem.Id, problem.Message));
    }
}
