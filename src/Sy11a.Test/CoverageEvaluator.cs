using System.Xml;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test;

// Pure core of the changed-lines coverage rule (R-080): takes the already-read
// Cobertura reports, evaluates them against the changed executable lines and
// the project map, and returns the findings and the SYT-RUN tool problems.
// The file-reading wrapper lives in Sy11a.Test.Cli.CoverageReportReader. With
// zero readable reports, a single SYT-COVERAGE note replaces the per-file
// "not measured" notes: their text, "no selected test project loads its
// assembly", would be false when the runner never produced a report, and
// silence at zero reports hides the missing signal entirely.
internal static class CoverageEvaluator
{
    public static (List<Finding> Findings, List<ToolProblem> Problems) Evaluate(
        IReadOnlyList<(string ReportPath, string? Xml, string? ReadError)> reports,
        string repositoryRoot,
        Func<string, bool> fileExists,
        ChangedLines changedLines,
        IReadOnlyList<string> projectDirectories,
        IReadOnlyList<string> solutionProjectDirectories,
        IReadOnlyList<string> testProjectDirectories)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(fileExists);
        ArgumentNullException.ThrowIfNull(changedLines);
        ArgumentNullException.ThrowIfNull(projectDirectories);
        ArgumentNullException.ThrowIfNull(solutionProjectDirectories);
        ArgumentNullException.ThrowIfNull(testProjectDirectories);

        (List<FileCoverage> coverages, List<ToolProblem> problems) = ParseReports(reports, repositoryRoot, fileExists);
        if (coverages.Count is 0)
        {
            return (NoReportFindings(changedLines, projectDirectories, solutionProjectDirectories, testProjectDirectories), problems);
        }

        FileCoverage merged = FileCoverage.Merge(coverages);
        ChangedLinesCoverageResult result = ChangedLinesCoverage.Evaluate(
            merged, changedLines, projectDirectories, solutionProjectDirectories, testProjectDirectories);
        List<Finding> findings = result.ToFindings(TestPolicy.ChangedLinesCoverageFloor);
        return (findings, problems);
    }

    // Parses every report's XML into a FileCoverage; an unreadable or malformed
    // XML becomes a SYT-RUN tool problem that names the file. The remaining
    // reports still contribute.
    private static (List<FileCoverage> Coverages, List<ToolProblem> Problems) ParseReports(
        IReadOnlyList<(string ReportPath, string? Xml, string? ReadError)> reports,
        string repositoryRoot,
        Func<string, bool> fileExists)
    {
        List<FileCoverage> coverages = [];
        List<ToolProblem> problems = [];
        foreach ((string reportPath, string? xml, string? readError) in reports)
        {
            if (readError is not null || xml is null)
            {
                problems.Add(new ToolProblem("SYT-RUN", $"could not read {RelativeToRepository(reportPath, repositoryRoot)}: {readError ?? "no content"}"));
                continue;
            }

            try
            {
                coverages.Add(CoberturaParser.Parse(xml, repositoryRoot, fileExists));
            }
            catch (XmlException ex)
            {
                problems.Add(new ToolProblem(
                    "SYT-RUN",
                    $"malformed {RelativeToRepository(reportPath, repositoryRoot)}: {ex.Message}"));
            }
        }

        return (coverages, problems);
    }

    // The no-report note: a single SYT-COVERAGE finding pinned to the first
    // (ordinal) changed `.cs` path outside the test projects and inside the
    // solution graph, or nothing when every changed `.cs` path is a test, a
    // deletion, or outside the solution graph (counts nowhere, no note).
    private static List<Finding> NoReportFindings(
        ChangedLines changedLines,
        IReadOnlyList<string> projectDirectories,
        IReadOnlyList<string> solutionProjectDirectories,
        IReadOnlyList<string> testProjectDirectories)
    {
        List<Finding> findings = [];
        string? firstPath = FirstProductionChangedCsPath(
            changedLines, projectDirectories, solutionProjectDirectories, testProjectDirectories);
        if (firstPath is not null)
        {
            findings.Add(new Finding(
                "SYT-COVERAGE",
                "note",
                "no coverage report was found in any test run directory; changed-lines coverage was not measured",
                firstPath,
                1,
                1,
                1,
                1,
                [],
                []));
        }

        return findings;
    }

    // The first changed `.cs` path (ordinal) whose deepest owning project is
    // not one of the selected test projects and is a project of the solution
    // graph, or null when there is none. A deleted file (no head lines) is
    // ignored along with every other file that cannot carry a SYT-COVERAGE
    // note.
    private static string? FirstProductionChangedCsPath(
        ChangedLines changedLines,
        IReadOnlyList<string> projectDirectories,
        IReadOnlyList<string> solutionProjectDirectories,
        IReadOnlyList<string> testProjectDirectories)
    {
        HashSet<string> testProjectDirectorySet = new(testProjectDirectories, StringComparer.Ordinal);
        HashSet<string> solutionProjectDirectorySet = new(solutionProjectDirectories, StringComparer.Ordinal);
        foreach (KeyValuePair<string, ChangedFileLines> entry in changedLines.Files.OrderBy(static e => e.Key, StringComparer.Ordinal))
        {
            if (!entry.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? owner = TestChangeAnalyzer.DeepestContaining(projectDirectories, entry.Key);
            if (owner is not null)
            {
                if (testProjectDirectorySet.Contains(owner))
                {
                    continue;
                }

                if (!solutionProjectDirectorySet.Contains(owner))
                {
                    continue;
                }
            }

            if (entry.Value.Ranges.Count is 0 && !entry.Value.WholeFile)
            {
                continue;
            }

            return entry.Key;
        }

        return null;
    }

    internal static string RelativeToRepository(string absolutePath, string repositoryRoot)
    {
        if (PathHelper.IsUnder(absolutePath, repositoryRoot))
        {
            return PathHelper.ToRepoRelative(absolutePath, repositoryRoot);
        }

        return absolutePath;
    }
}
