namespace Sy11a.Test;

// One row of the "Project runs" report section (R-074, #409): the project's
// repository-relative path, its tier, the wall time of its first run and its
// tier limit in minutes. ReportSectionsBuilder maps each Cli `ProjectRun` to
// this row, so ReportSections never references the Cli types.
internal sealed record ProjectRunRow(
    string ProjectPath,
    string Tier,
    TimeSpan Duration,
    double TierTimeoutMinutes);
