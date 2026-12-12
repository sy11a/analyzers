using Sy11a.Gate.Affected;

namespace Sy11a.Test;

// Changed-lines coverage (R-080): of the changed executable lines of the
// changed .cs files outside the test projects, the share any test of the run
// executed, as the merged Cobertura reports count hits. A changed .cs file
// no report measured is listed instead of counted. "Not measured" means no
// file of its owning project appears in the coverage at all (so no test of
// the run loaded the assembly), or the file has no owning project (no
// project directory contains it). When some other file of the same owning
// project has a coverage entry, the assembly was measured but this file has
// no executable lines (coverlet drops it); the file is skipped, no note.
// A changed .cs file whose deepest owning project, among all head
// `*.csproj`, is not a project of the solution graph is also skipped
// (counts nowhere, no note): fixture projects (e.g. test data under
// `fixtures/**`) end up in HeadProjectFiles even though no run loads them,
// and would otherwise be reported as "not measured" for a reason that is not
// the gate's concern.
internal static class ChangedLinesCoverage
{
    public static ChangedLinesCoverageResult Evaluate(
        FileCoverage coverage,
        ChangedLines changed,
        IReadOnlyCollection<string> projectDirectories,
        IReadOnlyCollection<string> solutionProjectDirectories,
        IReadOnlyCollection<string> testProjectDirectories)
    {
        ArgumentNullException.ThrowIfNull(coverage);
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(projectDirectories);
        ArgumentNullException.ThrowIfNull(solutionProjectDirectories);
        ArgumentNullException.ThrowIfNull(testProjectDirectories);

        HashSet<string> testProjectDirectorySet = new(testProjectDirectories, StringComparer.Ordinal);
        HashSet<string> solutionProjectDirectorySet = new(solutionProjectDirectories, StringComparer.Ordinal);
        HashSet<string> measuredProjectDirectories = MeasuredProjectDirectories(coverage, projectDirectories);

        List<ChangedFileEvaluation> evaluations = [];
        int total = 0;
        int covered = 0;
        foreach (KeyValuePair<string, ChangedFileLines> entry in changed.Files)
        {
            ChangedFileEvaluation evaluation = EvaluateFile(
                entry.Key,
                entry.Value,
                changed,
                coverage,
                projectDirectories,
                solutionProjectDirectorySet,
                testProjectDirectorySet,
                measuredProjectDirectories);
            total += evaluation.Total;
            covered += evaluation.Covered;
            evaluations.Add(evaluation);
        }

        SortedDictionary<string, IReadOnlyList<int>> uncoveredByFile = [with(StringComparer.Ordinal)];
        List<string> notMeasured = [];
        foreach (ChangedFileEvaluation evaluation in evaluations)
        {
            if (evaluation.NotMeasured)
            {
                notMeasured.Add(evaluation.Path);
            }
            else if (evaluation.Uncovered.Count > 0)
            {
                evaluation.Uncovered.Sort();
                uncoveredByFile[evaluation.Path] = evaluation.Uncovered;
            }
        }

        notMeasured.Sort(StringComparer.Ordinal);
        double? percentage = total is 0 ? null : covered * 100.0 / total;
        return new ChangedLinesCoverageResult(total, covered, percentage, uncoveredByFile, notMeasured);
    }

    // The set of project directories that have at least one file in the
    // coverage: for each covered path, its deepest owning project directory
    // among `projectDirectories`. A changed .cs file with no coverage entry
    // is "not measured" only when its owning project is not in this set (and
    // is not null); when it is, the assembly was measured, the file has no
    // executable lines, and it counts nowhere.
    private static HashSet<string> MeasuredProjectDirectories(
        FileCoverage coverage,
        IReadOnlyCollection<string> projectDirectories)
    {
        HashSet<string> measured = [with(StringComparer.Ordinal)];
        foreach (string path in coverage.Files.Keys)
        {
            string? owner = TestChangeAnalyzer.DeepestContaining(projectDirectories, path);
            if (owner is not null)
            {
                _ = measured.Add(owner);
            }
        }

        return measured;
    }

    // The deepest-owner rule, applied to every changed .cs file: a file whose
    // owning project is a test project or is not a project of the solution
    // graph is skipped, counts nowhere and gets no note. A file with no
    // owning project is never skipped by these rules: counted when it has a
    // coverage entry, otherwise not measured (unless deleted).
    private static ChangedFileEvaluation EvaluateFile(
        string path,
        ChangedFileLines change,
        ChangedLines changed,
        FileCoverage coverage,
        IReadOnlyCollection<string> projectDirectories,
        HashSet<string> solutionProjectDirectorySet,
        HashSet<string> testProjectDirectorySet,
        HashSet<string> measuredProjectDirectories)
    {
        if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return ChangedFileEvaluation.Skipped(path);
        }

        string? owner = TestChangeAnalyzer.DeepestContaining(projectDirectories, path);
        if (owner is not null)
        {
            if (testProjectDirectorySet.Contains(owner))
            {
                return ChangedFileEvaluation.Skipped(path);
            }

            if (!solutionProjectDirectorySet.Contains(owner))
            {
                // Not a project of the solution graph: skipped, no note.
                return ChangedFileEvaluation.Skipped(path);
            }
        }

        if (!coverage.Files.TryGetValue(path, out IReadOnlyDictionary<int, int>? lines))
        {
            // No coverage entry. A deleted file has no head lines and is
            // skipped. Otherwise the file is "not measured" only when no file
            // of its owning project appears in the coverage: a file with no
            // owning project (outside every project directory) is not
            // measured too, the way it is today. When another file of the
            // same owning project has a coverage entry, the assembly was
            // measured but this file has no executable lines (coverlet drops
            // it); skip it, no note.
            if (!change.WholeFile && change.Ranges.Count is 0)
            {
                return ChangedFileEvaluation.Skipped(path);
            }

            if (owner is not null && measuredProjectDirectories.Contains(owner))
            {
                return ChangedFileEvaluation.Skipped(path);
            }

            return ChangedFileEvaluation.NotMeasuredFile(path);
        }

        return CountCoverage(path, changed, lines);
    }

    // Counts a file that has a coverage entry: iterates the entry's lines,
    // picks the changed ones through ChangedLines.Touches, and records
    // uncovered line numbers.
    private static ChangedFileEvaluation CountCoverage(
        string path,
        ChangedLines changed,
        IReadOnlyDictionary<int, int> lines)
    {
        List<int> uncovered = [];
        int total = 0;
        int covered = 0;
        foreach (KeyValuePair<int, int> line in lines)
        {
            if (!changed.Touches(path, line.Key, line.Key))
            {
                continue;
            }

            total++;
            if (line.Value > 0)
            {
                covered++;
            }
            else
            {
                uncovered.Add(line.Key);
            }
        }

        return ChangedFileEvaluation.Counted(path, total, covered, uncovered);
    }

    // Per-file outcome of EvaluateFile: skipped (not a .cs file, or under a
    // test project, or a .cs file outside the solution graph, or a deleted
    // file, or a .cs file with no executable lines in an assembly a run
    // measured), not measured (a changed .cs file no run loaded the assembly
    // of), or counted (number of executable changed lines, how many a test
    // executed, and the uncovered lines).
    private sealed class ChangedFileEvaluation
    {
        private ChangedFileEvaluation(string path, int total, int covered, List<int> uncovered, bool notMeasured)
        {
            Path = path;
            Total = total;
            Covered = covered;
            Uncovered = uncovered;
            NotMeasured = notMeasured;
        }

        public string Path { get; }

        public int Total { get; }

        public int Covered { get; }

        public List<int> Uncovered { get; }

        public bool NotMeasured { get; }

        public static ChangedFileEvaluation Skipped(string path) => new(path: path, total: 0, covered: 0, uncovered: [], notMeasured: false);

        public static ChangedFileEvaluation NotMeasuredFile(string path) => new(path: path, total: 0, covered: 0, uncovered: [], notMeasured: true);

        public static ChangedFileEvaluation Counted(string path, int total, int covered, List<int> uncovered) =>
            new(path: path, total: total, covered: covered, uncovered: uncovered, notMeasured: false);
    }
}
