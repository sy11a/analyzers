using System.Collections.Immutable;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Analyzers.Architecture;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Metrics;

namespace Sy11a.Arch.Cli;

// Measures every loaded project, returning the `ProjectInputs` the
// merge consumes. One call per project; the merge is the place that
// joins the inputs with the manifest's entries for the same project
// and reasons about the finding kinds. The same generated-code
// filter the init self-check applies (case 0003 R-050) runs here:
// findings whose symbol is fully generated would not be reported by
// the analyzer, so the merge must not surface them either.
internal static class DebtProjectMeasurer
{
    // `repositoryRoot` is the repository the manifest lives in: the
    // boundary of the depth of inheritance (the walk stops at the first
    // base from outside the repository, the rule the analyzer applies).
    // It is null when the caller does not know it: the boundary is then
    // unknown and every base is walked, as before the boundary existed.
    public static List<ProjectInputs> MeasureAll(
        IReadOnlyDictionary<string, LoadedProject> projectsByAssembly,
        IReadOnlyDictionary<string, LoadedSolution> solutionsByProject,
        IReadOnlyDictionary<string, List<MetricDebtEntry>> loadedEntriesByProject,
        CancellationToken cancellationToken,
        string? repositoryRoot = null)
    {
        // The boundary scope of the run, created once.
        // Without a repository root the boundary is unknown and every base is
        // walked, as before the boundary existed.
        RepositoryBoundaryScope? boundary = RepositoryBoundaryScope.For(repositoryRoot);
        List<ProjectInputs> inputs = [];
        foreach ((string assembly, LoadedProject project, LoadedSolution solution, IReadOnlyList<MetricDebtEntry> entries)
            in DebtProjectMeasurer.ProjectsWithEntries(projectsByAssembly, solutionsByProject, loadedEntriesByProject))
        {
            AnalyzerConfigOptionsProvider? provider = HandWrittenCode.GetProvider(solution, project);
            CodeMetricData root = RepositoryBoundaryScope.Measure(boundary, project.Compilation, cancellationToken);
            ImmutableArray<MetricFinding> findings = FilterGenerated(MetricEvaluator.Evaluate(root, entries), provider, cancellationToken);
            inputs.Add(new ProjectInputs(assembly, entries, findings, provider, cancellationToken));
        }

        return inputs;
    }

    // Each project with its solution and its debt entries, none when it has no entry.
    internal static IEnumerable<(string Assembly, LoadedProject Project, LoadedSolution Solution,
        IReadOnlyList<MetricDebtEntry> Entries)> ProjectsWithEntries(
        IReadOnlyDictionary<string, LoadedProject> projectsByAssembly,
        IReadOnlyDictionary<string, LoadedSolution> solutionsByProject,
        IReadOnlyDictionary<string, List<MetricDebtEntry>> entriesByProject)
    {
        foreach (KeyValuePair<string, LoadedProject> pair in projectsByAssembly)
        {
            IReadOnlyList<MetricDebtEntry> entries = entriesByProject.TryGetValue(pair.Key, out List<MetricDebtEntry>? list) ? list : [];
            LoadedSolution solution = solutionsByProject[pair.Key];
            yield return (pair.Key, pair.Value, solution, entries);
        }
    }

    private static ImmutableArray<MetricFinding> FilterGenerated(
        ImmutableArray<MetricFinding> findings,
        AnalyzerConfigOptionsProvider? provider,
        CancellationToken cancellationToken)
    {
        ImmutableArray<MetricFinding>.Builder builder = ImmutableArray.CreateBuilder<MetricFinding>(findings.Length);
        foreach (MetricFinding finding in findings)
        {
            if (finding.Symbol is not null && !HandWrittenCode.HasLocation(finding.Symbol, provider, cancellationToken))
            {
                continue;
            }

            builder.Add(finding);
        }

        return builder.ToImmutable();
    }
}
