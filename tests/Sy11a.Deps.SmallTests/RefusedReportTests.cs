using Sy11a.Deps.Cli;
using Sy11a.Gate;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The report of a refused run (issue #968): the deviations the run was refused under when the run knew them, and no settings
/// section at all when it did not — a refusal before the settings were read carries none.
/// </summary>
public sealed class RefusedReportTests
{
    private static readonly ReportSetting _deviation =
        new("deps.tfm.excludeProjects", "[]", "[tests/**]", Ceiling: null, "tfm exclude projects [] → [tests/**]");

    [Fact]
    public void The_error_report_carries_the_settings_the_run_was_refused_under()
    {
        CheckReport report = DepsReports.Error(
            new ToolProblem("SYV-TFM", "a.csproj: no target framework is declared"),
            [_deviation]);

        Assert.Equal(CheckStatus.Error, report.Status);
        Assert.Equal(2, report.ExitCode);
        Assert.Equal([_deviation], report.Sections?.Settings);
    }

    [Fact]
    public void The_error_report_of_a_refusal_that_knew_no_settings_has_no_settings_section()
    {
        CheckReport report = DepsReports.Error(
            new ToolProblem("SYV-USAGE", "exactly one of --full or --affected is required"));

        Assert.Equal(CheckStatus.Error, report.Status);
        Assert.Equal(2, report.ExitCode);
        Assert.Null(report.Sections?.Settings);
    }

    [Fact]
    public void The_error_report_of_many_problems_carries_the_settings_too()
    {
        CheckReport report = DepsReports.Error(
            [
                new ToolProblem("SYV-TFM", "a.csproj: no target framework is declared"),
                new ToolProblem("SYV-TFM", "b.csproj: no target framework is declared"),
            ],
            [_deviation]);

        Assert.Equal(2, report.Problems.Count);
        Assert.Equal([_deviation], report.Sections?.Settings);
    }
}
