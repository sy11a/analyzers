using System.Collections.Immutable;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Analyzers.Architecture;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Metrics;

namespace Sy11a.Arch.Cli;

// Re-evaluates the manifest with the merged entries, to confirm the
// only findings the new manifest produces are the ones the run
// chose to leave outstanding (`regressed` always; `would add` only
// when `--add-new` is not in effect). Any other finding means the
// splice would re-introduce debt, and the command refuses to write.
// The evaluator's findings are filtered by the same generated-code
// rule as the analyzer and the init self-check, so a generated-code
// symbol does not block a write.
internal static class DebtReEvaluator
{
    // `repositoryRoot` is the repository the manifest lives in: the
    // boundary of the depth of inheritance (the walk stops at the first
    // base from outside the repository, the rule the analyzer applies).
    // It is null when the caller does not know it: the boundary is then
    // unknown and every base is walked, as before the boundary existed.
    public static bool ReEvaluate(
        IReadOnlyDictionary<string, LoadedProject> projectsByAssembly,
        IReadOnlyDictionary<string, LoadedSolution> solutionsByProject,
        IReadOnlyList<MetricDebtDraftEntry> mergedEntries,
        DebtReport report,
        string? repositoryRoot,
        CancellationToken cancellationToken)
    {
        // The boundary scope of the run, created once.
        // Without a repository root the boundary is unknown and every base is
        // walked, as before the boundary existed.
        RepositoryBoundaryScope? boundary = RepositoryBoundaryScope.For(repositoryRoot);
        HashSet<(string Project, string Symbol, string Metric)> allowed = BuildAllowedSet(report);
        Dictionary<string, List<MetricDebtEntry>> entriesByProject = BuildEntriesByProject(mergedEntries);
        foreach ((string assembly, LoadedProject project, LoadedSolution solution, IReadOnlyList<MetricDebtEntry> entries)
            in DebtProjectMeasurer.ProjectsWithEntries(projectsByAssembly, solutionsByProject, entriesByProject))
        {
            if (!ProjectReEvaluates(solution, project, entries, assembly, allowed, boundary, cancellationToken))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ProjectReEvaluates(
        LoadedSolution solution,
        LoadedProject project,
        IReadOnlyList<MetricDebtEntry> entries,
        string assemblyName,
        HashSet<(string Project, string Symbol, string Metric)> allowed,
        RepositoryBoundaryScope? boundary,
        CancellationToken cancellationToken)
    {
        CodeMetricData root = RepositoryBoundaryScope.Measure(boundary, project.Compilation, cancellationToken);
        ImmutableArray<MetricFinding> findings = MetricEvaluator.Evaluate(root, entries);
        AnalyzerConfigOptionsProvider? provider = HandWrittenCode.GetProvider(solution, project);
        foreach (MetricFinding finding in findings)
        {
            if (finding.Symbol is not null && !HandWrittenCode.HasLocation(finding.Symbol, provider, cancellationToken))
            {
                continue;
            }

            if (!allowed.Contains(KeyOf(finding, assemblyName)))
            {
                return false;
            }
        }

        return true;
    }

    private static HashSet<(string Project, string Symbol, string Metric)> BuildAllowedSet(DebtReport report)
    {
        HashSet<(string Project, string Symbol, string Metric)> allowed = [];
        foreach (DebtReportRow row in report.Regressed)
        {
            _ = allowed.Add((row.Project, row.Symbol, row.Metric));
        }

        foreach (DebtReportRow row in report.WouldAdd)
        {
            _ = allowed.Add((row.Project, row.Symbol, row.Metric));
        }

        return allowed;
    }

    private static Dictionary<string, List<MetricDebtEntry>> BuildEntriesByProject(IReadOnlyList<MetricDebtDraftEntry> entries)
    {
        Dictionary<string, List<MetricDebtEntry>> byProject = [with(StringComparer.Ordinal)];
        foreach (MetricDebtDraftEntry draft in entries)
        {
            if (!byProject.TryGetValue(draft.Project, out List<MetricDebtEntry>? list))
            {
                list = [];
                byProject[draft.Project] = list;
            }

            list.Add(new MetricDebtEntry(
                draft.Project,
                draft.Symbol,
                draft.CyclomaticComplexity,
                draft.MaintainabilityIndex,
                draft.ClassCoupling,
                draft.DepthOfInheritance,
                default));
        }

        return byProject;
    }

    private static (string Project, string Symbol, string Metric) KeyOf(MetricFinding finding, string fallbackProject)
    {
        if (finding.Entry is { } entry)
        {
            return (entry.Project, entry.Symbol, finding.Key);
        }

        string symbol = finding.Symbol?.GetDocumentationCommentId() ?? string.Empty;
        return (fallbackProject, symbol, finding.Key);
    }
}
