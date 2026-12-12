using Sy11a.Gate.Workspace;

namespace Sy11a.Gate.Tests;

public sealed class ProfileReportsTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public void Error_BuildsTheSchemaOneErrorReportWithExitTwo()
    {
        ProfileProblem[] problems = [new(Id: "SY-X", Message: "first"), new(Id: "SY-Y", Message: "second")];

        ProfileReport report = ProfileReports.Error("main", Sha, "1.2.3", "2026-10-16T00:00:00Z", problems);

        Assert.Equal(1, report.SchemaVersion);
        Assert.Equal("error", report.Status);
        Assert.Equal(2, report.ExitCode);
        Assert.Equal("main", report.BaseRef);
        Assert.Equal(Sha, report.BaseSha);
        Assert.Equal(0, report.ChangedFiles);
        Assert.Equal("1.2.3", report.ToolVersion);
        Assert.Equal("2026-10-16T00:00:00Z", report.CreatedUtc);
        Assert.Empty(report.Failing);
        Assert.Empty(report.Nearby);
        Assert.Empty(report.Bypasses);
        Assert.Equal(problems, report.Problems);
        Assert.Equal(0, report.UnchangedFileFindings);
        Assert.Null(report.Tool);
    }

    [Fact]
    public void Error_NullBaseRefBecomesEmptyAndNullBaseShaIsKept()
    {
        ProfileReport report = ProfileReports.Error(baseRef: null, baseSha: null, "v", "t", []);

        Assert.Equal(string.Empty, report.BaseRef);
        Assert.Null(report.BaseSha);
        Assert.Empty(report.Problems);
    }

    [Fact]
    public void Error_ToolIsSetWhenPassed()
    {
        ProfileReport report = ProfileReports.Error("main", Sha, "v", "t", [], "sy11a-arch");

        Assert.Equal("sy11a-arch", report.Tool);
    }
}
