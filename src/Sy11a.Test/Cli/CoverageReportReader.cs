using System.Xml;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// The file-reading wrapper around the pure coverage core
// (Sy11a.Test.CoverageEvaluator). It lists the top-level
// `coverage.cobertura.*.xml` reports of every selected test project's
// results directory, reads each — link-safe (#884): the results directory
// is the sandbox's one writable bind, so RunResultFile refuses a link, a
// FIFO and every file past the Cobertura bound — and forwards the lot to
// the core. Listed files that vanish before the read are silent; a
// listing or read failure on the directory becomes a SYT-RUN tool
// problem. The retry subdirectory (T24b) is never passed in,
// so the parser never sees its reports.
internal static class CoverageReportReader
{
    // Glob coverlet.MTP names: coverage.cobertura.<timestamp>.xml.
    private const string CoberturaGlob = "coverage.cobertura.*.xml";

    // Reads the coverage by tier for the R-081 / R-082 rules (T25b-4): the
    // union of every run's top-level Cobertura report is the all-tiers map;
    // the union of the small-tier runs' reports is the small-tier map. The
    // retry subdirectory (T24b) is never passed in. An unreadable or
    // malformed report is skipped silently: the R-080 pass already reported
    // it as SYT-RUN (the listing error / the file's IOException / the
    // malformed XML), and the rules need every report they can read.
    public static (FileCoverage AllTiers, FileCoverage Small) ReadByTier(
        IReadOnlyList<ProjectRun> runs,
        string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        List<FileCoverage> all = [];
        List<FileCoverage> small = [];
        foreach (ProjectRun run in runs)
        {
            FileCoverage coverage = ReadOne(run.ResultsDirectory, repositoryRoot);
            all.Add(coverage);
            if (string.Equals(run.Tier, "small", StringComparison.Ordinal))
            {
                small.Add(coverage);
            }
        }

        return (FileCoverage.Merge(all), FileCoverage.Merge(small));
    }

    // Reads the top-level Cobertura reports of one results directory and merges
    // them into a single FileCoverage. CollectReports returns the (path, xml,
    // readError) tuples; an unreadable XML is silently dropped (the R-080 pass
    // reported it), a readable XML is parsed and added, a malformed XML is
    // silently dropped (the R-080 pass reported it). The local empty problems
    // list keeps the directory-level SYT-RUN from being added twice.
    private static FileCoverage ReadOne(string resultsDirectory, string repositoryRoot)
    {
        List<(string ReportPath, string? Xml, string? ReadError)> reports = [];
        CollectReports(resultsDirectory, repositoryRoot, reports, []);

        List<FileCoverage> parsed = [];
        foreach ((_, string? xml, _) in reports)
        {
            if (xml is null)
            {
                continue;
            }

            try
            {
                parsed.Add(CoberturaParser.Parse(xml, repositoryRoot, static path => File.Exists(path)));
            }
            catch (XmlException)
            {
                // The R-080 pass already reported it as SYT-RUN.
            }
        }

        return parsed.Count is 1 ? parsed[0] : FileCoverage.Merge(parsed);
    }

    // The R-080 evaluation of one run: reads the Cobertura reports of the
    // given result directories (only the projects that RAN have one) and
    // classifies the changed files against `testProjects`. `testProjects`
    // is the SELECTION, not the running set (#1079): a changed file of a
    // skipped tier's test project must classify as a test-project file
    // (skipped) and not as a production gap — only the run is partial.
    public static void Evaluate(
        IReadOnlyList<string> runDirectories,
        string repositoryRoot,
        ChangedLines changedLines,
        IReadOnlyList<TestProject> testProjects,
        IReadOnlyList<string> headProjectFiles,
        IReadOnlyList<string> solutionProjectDirectories,
        List<Finding> findings,
        List<ToolProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(runDirectories);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(changedLines);
        ArgumentNullException.ThrowIfNull(testProjects);
        ArgumentNullException.ThrowIfNull(headProjectFiles);
        ArgumentNullException.ThrowIfNull(solutionProjectDirectories);
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(problems);

        List<string> projectDirectories = [.. headProjectFiles.Select(static p => TestChangeAnalyzer.GetProjectDirectory(p))];
        List<string> testProjectDirectories = [.. testProjects.Select(static p => TestChangeAnalyzer.GetProjectDirectory(p.RepoRelativePath))];

        List<(string ReportPath, string? Xml, string? ReadError)> reports = [];
        foreach (string directory in runDirectories)
        {
            CollectReports(directory, repositoryRoot, reports, problems);
        }

        (List<Finding> coreFindings, List<ToolProblem> coreProblems) = CoverageEvaluator.Evaluate(
            reports, repositoryRoot, static path => File.Exists(path), changedLines,
            projectDirectories, solutionProjectDirectories, testProjectDirectories);
        findings.AddRange(coreFindings);
        problems.AddRange(coreProblems);
    }

    // Enumerates Cobertura reports at the top level of one results directory,
    // reads each, and appends it to `reports`. A directory that cannot be
    // listed (it is missing, inaccessible, or some other I/O failure) becomes
    // a SYT-RUN tool problem naming the directory; the read of an individual
    // file does the same. A file that is deleted between the enumeration
    // and the read is silent. The read itself is link-safe (#884):
    // RunResultFile refuses a link, a FIFO or any file that is not a regular
    // one — the results directory is the sandbox's one writable bind — and
    // bounds the read at the Cobertura cap; the refusal flows on as the
    // tuple's read error, the same channel an IOException took, so the
    // R-080 pass reports it as SYT-RUN.
    private static void CollectReports(
        string directory,
        string repositoryRoot,
        List<(string ReportPath, string? Xml, string? ReadError)> reports,
        List<ToolProblem> problems)
    {
        IEnumerable<string> reportFiles;
        try
        {
            reportFiles = Directory.EnumerateFiles(
                directory,
                CoberturaGlob,
                SearchOption.TopDirectoryOnly);
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }
        catch (IOException ex)
        {
            problems.Add(LsProblem(directory, ex, repositoryRoot));
            return;
        }
        catch (UnauthorizedAccessException ex)
        {
            problems.Add(LsProblem(directory, ex, repositoryRoot));
            return;
        }

        foreach (string report in reportFiles)
        {
            RunResultRead read = RunResultFile.TryRead(report, repositoryRoot, RunResultFile.MaxCoberturaFileBytes);
            if (read.Missing)
            {
                continue;
            }

            if (read.Refusal is { } refusal)
            {
                reports.Add((report, null, refusal));
                continue;
            }

            reports.Add((report, read.Text, null));
        }
    }

    private static ToolProblem LsProblem(string directory, Exception ex, string repositoryRoot) =>
        new("SYT-RUN", $"could not list coverage reports in {CoverageEvaluator.RelativeToRepository(directory, repositoryRoot)}: {ex.Message}");
}