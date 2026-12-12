using System.Globalization;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.SmallTests;

public sealed class WorkspaceReportWriterTests : IDisposable
{
    private readonly string _workspace = Directory.CreateTempSubdirectory("sy11a-wsreports-").FullName;

    public void Dispose() => Directory.Delete(_workspace, recursive: true);

    [Fact]
    public void LintFacade_PrunesOnlyCheckPairsAndLeavesArchPairs()
    {
        string reports = SeedReports(checkPairs: ProfileDefaults.ReportsKept + 3, archPairs: 5);

        _ = WorkspaceReportWriter.Write(_workspace, Report(), "md", ProfileReportWriter.Tool);

        Assert.Equal(ProfileDefaults.ReportsKept, Directory.GetFiles(reports, "*-check.json").Length);
        Assert.Equal(ProfileDefaults.ReportsKept, Directory.GetFiles(reports, "*-check.md").Length);
        Assert.False(File.Exists(Path.Combine(reports, Stamp(1) + "-check.json")));
        Assert.Equal(5, Directory.GetFiles(reports, "*-arch.json").Length);
        Assert.Equal(5, Directory.GetFiles(reports, "*-arch.md").Length);
        Assert.True(File.Exists(Path.Combine(reports, "operator-notes.txt")));
    }

    private static string Stamp(int i) => string.Create(CultureInfo.InvariantCulture, $"20200101-000000-{i:D3}");

    private string SeedReports(int checkPairs, int archPairs)
    {
        string reports = Path.Combine(_workspace, "reports");
        _ = Directory.CreateDirectory(reports);
        for (int i = 1; i <= Math.Max(checkPairs, archPairs); i++)
        {
            if (i <= checkPairs)
            {
                File.WriteAllText(Path.Combine(reports, Stamp(i) + "-check.json"), "{}");
                File.WriteAllText(Path.Combine(reports, Stamp(i) + "-check.md"), "md");
            }

            if (i <= archPairs)
            {
                File.WriteAllText(Path.Combine(reports, Stamp(i) + "-arch.json"), "{}");
                File.WriteAllText(Path.Combine(reports, Stamp(i) + "-arch.md"), "md");
            }
        }

        File.WriteAllText(Path.Combine(reports, "operator-notes.txt"), "keep me");
        return reports;
    }

    private static ProfileReport Report()
        => new(1, "clean", 0, "base", "0123456789abcdef", 1, "1.0.0", "2026-10-15T00:00:00.0000000Z", [], [], [], [], 0);
}
