using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #494 item 4: the census writes its error reports under its own descriptor, so they are named, headed and pruned apart
/// from <c>check</c>'s.
/// </summary>
[Collection(LintReportFileTests.ConsoleName)]
public sealed class ProfileErrorReportTests : IDisposable
{
    private readonly TempDirectory _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public void TheCensusWriter_HasItsOwnDescriptor_AndCheckKeepsTheOld()
    {
        Assert.Equal(new WorkspaceTool("sy11a-lint", "check", 20), ProfileErrorReport.Check.Tool);
        Assert.Equal(new WorkspaceTool("sy11a-lint check --census", "census", 20), ProfileErrorReport.Census.Tool);
    }

    [Fact]
    public void ACensusErrorReport_IsACensusPair_HeadedByTheCensus_AndNoCheckPair()
    {
        (int exitCode, string output) = Write(ProfileErrorReport.Census);

        Assert.Equal(2, exitCode);
        Assert.StartsWith("sy11a-lint check --census: error vs main", output, StringComparison.Ordinal);
        _ = Assert.Single(Directory.GetFiles(_workspace.Combine("reports"), "*-census.json"));
        _ = Assert.Single(Directory.GetFiles(_workspace.Combine("reports"), "*-census.md"));
        Assert.Empty(Directory.GetFiles(_workspace.Combine("reports"), "*-check.*"));
    }

    [Fact]
    public void ACheckErrorReport_IsStillACheckPair_HeadedByLint()
    {
        (int exitCode, string output) = Write(ProfileErrorReport.Check);

        Assert.Equal(2, exitCode);
        Assert.StartsWith("sy11a-lint: error vs main", output, StringComparison.Ordinal);
        _ = Assert.Single(Directory.GetFiles(_workspace.Combine("reports"), "*-check.json"));
        Assert.Empty(Directory.GetFiles(_workspace.Combine("reports"), "*-census.*"));
    }

    // Twenty check pairs are all check keeps; a census error must not push the oldest one out.
    [Fact]
    public void ACensusErrorReport_DoesNotCountTowardCheckPruning()
    {
        for (int i = 0; i < ProfileDefaults.ReportsKept; i++)
        {
            string stamp = new DateTime(2026, 1, 1, 0, i, 0, DateTimeKind.Utc).ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
            _ = _workspace.WriteFile($"reports/{stamp}-check.json", "{}");
            _ = _workspace.WriteFile($"reports/{stamp}-check.md", "x");
        }

        string[] before = Directory.GetFiles(_workspace.Combine("reports"), "*-check.*");

        _ = Write(ProfileErrorReport.Census);

        Assert.Equal(before.Order(StringComparer.Ordinal), Directory.GetFiles(_workspace.Combine("reports"), "*-check.*").Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal(ProfileDefaults.ReportsKept * 2, before.Length);
    }

    private (int ExitCode, string Output) Write(WorkspaceErrorReport report)
    {
        TextWriter originalOut = Console.Out;
        using StringWriter stdout = new();
        Console.SetOut(stdout);
        try
        {
            int exitCode = report.WriteErrorReport(_workspace.Path, "main", baseSha: null, "1.2.3", [new ProfileProblem("SY-GIT", "no base")]);
            return (exitCode, stdout.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }
}
