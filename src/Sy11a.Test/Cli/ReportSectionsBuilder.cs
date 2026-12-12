namespace Sy11a.Test.Cli;

// Builds the report-only Markdown sections (T26a, R-074 / R-085 / R-086 /
// R-087) from the projects the runner actually ran. The "Project runs" table
// (R-074, #409) lists each project's first-run wall time as a share of its
// tier limit, slowest first (ties: ordinal by project path), so a project
// exceeding the limit is visible at that level rather than as if every test
// were well under it; the pyramid (R-085) counts one row per TRX result,
// whatever the outcome, per tier; the slowest tests (R-087) take the 10
// longest (TestPolicy.SlowestTestsCount) and break ties on name then project
// path, with durations only — one test against the project-wide tier limit
// reads as headroom that is not there; the limit's share is in "Project runs";
// the small-candidates section (R-086) runs in both modes, empty when no
// medium or large test project ran. The Cli-to-pure mapping keeps
// CheckCommand free of TrxTestResult, ProjectRunRow, TimedTest, TestPyramid,
// SlowestTests, SmallCandidatesSection or ReportSections. The wall time of the
// whole run (the pool's, not the sum of the project runs) rides along and is
// printed beside the project runs when the caller knows it.
internal static class ReportSectionsBuilder
{
    public static string Build(
        IReadOnlyList<ProjectRun> projectRuns,
        string mode,
        CscEvidenceIndex evidence,
        string repositoryRoot,
        CancellationToken ct,
        TimeSpan? wallTime = null)
    {
        ArgumentNullException.ThrowIfNull(projectRuns);
        ArgumentNullException.ThrowIfNull(mode);
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        if (projectRuns.Count is 0)
        {
            return string.Empty;
        }

        List<string> tierPerResult = [];
        List<TimedTest> timed = [];
        List<ProjectRunRow> runRows = [];
        foreach (ProjectRun run in projectRuns)
        {
            // An unknown tier leaves 0 minutes, which the report prints as "-";
            // selection already rejects unknown tiers.
            _ = TierLimits.TryGet(run.Tier, out TestTierLimit limit);
            runRows.Add(new ProjectRunRow(
                run.RepoRelativePath,
                run.Tier,
                run.FirstRunDuration,
                limit.Minutes));
            foreach (TrxTestResult result in run.FirstRunTrxResults)
            {
                tierPerResult.Add(run.Tier);
                if (result.Duration is TimeSpan duration)
                {
                    timed.Add(new TimedTest(result.TestName, run.RepoRelativePath, run.Tier, duration));
                }
            }
        }

        // Slowest first, ties: ordinal by project path (R-074, #409).
        IReadOnlyList<ProjectRunRow> sortedRunRows = runRows
            .OrderByDescending(static r => r.Duration)
            .ThenBy(static r => r.ProjectPath, StringComparer.Ordinal)
            .ToList();

        TestPyramid pyramid = TestPyramid.Compute(tierPerResult);
        IReadOnlyList<TimedTest> slowest = SlowestTests.Select(timed, TestPolicy.SlowestTestsCount);
        string smallCandidates = SmallCandidatesReport.Build(projectRuns, evidence, repositoryRoot, ct);
        return ReportSections.Render(pyramid, sortedRunRows, slowest, mode, projectRuns.Count, smallCandidates, wallTime);
    }
}
