using System.Collections.Immutable;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// Builds the Markdown that `sy11a-arch check` appends after
// `MarkdownReport.Render` (case 0004 R-011, R-031, R-056, plan Shape 8). `CheckCommand` is
// over the SYA0103 coupling limit when this wiring lives in it; offloading the metrics, the
// LCOM4 walk, the coupling computation, the diagram text, the debt list, the duplicate
// scan (jscpd), and the structural-candidates walk into one type keeps `CheckCommand`
// orchestration-only.
//
// Two modes are produced:
//   - `BuildFull`: the module diagram, the debt list, the Ca/Ce/I/A/D tables (projects,
//     then modules), LCOM4, change coupling, and the Type 1/2 clone list.
//   - `BuildAffected`: Ca/Ce/I/A/D and LCOM4 for the affected projects only (rows of other
//     units dropped; module rows are not shown), change coupling, and the advisory
//     duplicates sections (Type 3 clones and structural candidates).
//
// Sections are report-only: nothing in the builder touches the run's status, exit code, or
// SARIF.
//
// The debt list comes from the rule-pass engine (`BuildDebtEntries`) and is built before
// the diagram, so the diagram work cannot widen the run's findings.
internal static class ReportSectionsBuilder
{
    // The sections are the run's `sections` phase (#1368 C8, a stderr line only).
    public static string BuildFull(
        LoadedSolution loaded,
        string repositoryRoot,
        ImmutableArray<ManifestModule> modules,
        UseCollection uses,
        RulePassContext context,
        string couplingLogText,
        IReadOnlyList<CloneRow> clones,
        bool notesHeadingAlreadyEmitted,
        CancellationToken cancellationToken)
    {
        return PhaseTiming.Time(
            "sections",
            () => BuildFullSections(loaded, repositoryRoot, modules, uses, context, couplingLogText, clones, notesHeadingAlreadyEmitted, cancellationToken));
    }

    private static string BuildFullSections(
        LoadedSolution loaded,
        string repositoryRoot,
        ImmutableArray<ManifestModule> modules,
        UseCollection uses,
        RulePassContext context,
        string couplingLogText,
        IReadOnlyList<CloneRow> clones,
        bool notesHeadingAlreadyEmitted,
        CancellationToken cancellationToken)
    {
        UseBasedMetrics.Report metrics = UseBasedMetrics.Compute(loaded, modules, cancellationToken);

        Lcom4Calculator.Report lcom4 = Lcom4Calculator.Compute(loaded, cancellationToken);

        ChangeCouplingInput couplingInput = ChangeCouplingInput.Build(loaded, repositoryRoot);
        CouplingReport coupling = ChangeCouplingCalculator.Compute(
            couplingLogText,
            couplingInput.Entities,
            allowedEntityPaths: null);

        List<DebtEntry> debt = BuildDebtEntries(context);

        DiagramRenderer.Result diagram = DiagramRenderer.RenderModuleDiagram(context.Manifest, uses.Uses);

        string archSections = ArchReportSections.RenderFull(
            diagram.Mermaid,
            debt,
            metrics,
            lcom4.Types,
            lcom4.Trimmed,
            coupling,
            coupling.GitUnavailable,
            notesHeadingAlreadyEmitted);

        string cloneSection = CloneReportSection.RenderFull(clones);

        return archSections + cloneSection;
    }

    // The sections are the run's `sections` phase (#1368 C8, a stderr line only).
    public static string BuildAffected(
        LoadedSolution loaded,
        string repositoryRoot,
        ImmutableArray<ManifestModule> modules,
        IReadOnlySet<string> allowedProjectPaths,
        string couplingLogText,
        IReadOnlyList<CloneRow> advisory,
        IReadOnlyList<StructuralCandidate> structuralCandidates,
        bool notesHeadingAlreadyEmitted,
        CancellationToken cancellationToken)
    {
        return PhaseTiming.Time(
            "sections",
            () => BuildAffectedSections(loaded, repositoryRoot, modules, allowedProjectPaths, couplingLogText, advisory, structuralCandidates, notesHeadingAlreadyEmitted, cancellationToken));
    }

    private static string BuildAffectedSections(
        LoadedSolution loaded,
        string repositoryRoot,
        ImmutableArray<ManifestModule> modules,
        IReadOnlySet<string> allowedProjectPaths,
        string couplingLogText,
        IReadOnlyList<CloneRow> advisory,
        IReadOnlyList<StructuralCandidate> structuralCandidates,
        bool notesHeadingAlreadyEmitted,
        CancellationToken cancellationToken)
    {
        UseBasedMetrics.Report allMetrics = UseBasedMetrics.Compute(loaded, modules, cancellationToken);

        Dictionary<string, string> assemblyToPath = BuildAssemblyToProjectPath(loaded);
        List<UseBasedMetrics.Row> filteredProjects = [];
        foreach (UseBasedMetrics.Row row in allMetrics.Projects)
        {
            if (!assemblyToPath.TryGetValue(row.Unit, out string? path))
            {
                continue;
            }

            if (!allowedProjectPaths.Contains(path))
            {
                continue;
            }

            filteredProjects.Add(row);
        }

        UseBasedMetrics.Report filteredMetrics = new(filteredProjects, Array.Empty<UseBasedMetrics.Row>());

        // Filtering the allowed set is the calculator's job: passing
        // `allowedProjectPaths` here means the keep/cut happens on the affected types only,
        // so a type that ranks 21+ in the full graph but is the most-cohesive affected type
        // still appears in the affected report, and `Trimmed` counts only the affected types
        // that were dropped.
        Lcom4Calculator.Report affectedLcom4 = Lcom4Calculator.Compute(loaded, allowedProjectPaths, cancellationToken);
        List<Lcom4Calculator.TypeResult> filteredLcom4 = [.. affectedLcom4.Types];

        ChangeCouplingInput couplingInput = ChangeCouplingInput.Build(loaded, repositoryRoot);
        IReadOnlySet<string> allowedEntities = couplingInput.AllowedEntityPaths(allowedProjectPaths);
        CouplingReport coupling = ChangeCouplingCalculator.Compute(
            couplingLogText,
            couplingInput.Entities,
            allowedEntities);

        string archSections = ArchReportSections.RenderAffected(
            filteredMetrics,
            filteredLcom4,
            affectedLcom4.Trimmed,
            coupling,
            coupling.GitUnavailable,
            notesHeadingAlreadyEmitted);

        string cloneSection = CloneReportSection.RenderAffected(advisory, structuralCandidates);

        return archSections + cloneSection;
    }

    private static Dictionary<string, string> BuildAssemblyToProjectPath(LoadedSolution loaded)
    {
        Dictionary<string, string> result = [with(StringComparer.Ordinal)];
        foreach (LoadedProject project in loaded.Projects)
        {
            string normalized = ProcessHelpers.NormalizeFullPath(project.FilePath);
            _ = result.TryAdd(project.AssemblyName, normalized);
        }

        return result;
    }

    // One row per `to` of every `debt: true` rule, ordinal-sorted by `from`
    // then target. "Still occurs" uses the same lookup as
    // `ManifestNamesChecks.CheckDeadDebtTargets`: `RuleTarget` has no `Equals`
    // override, so the default `HashSet<RuleTarget>` is reference identity
    // there and here, and the same `RuleTarget` instances appear on both
    // sides because the rule passes saw the same manifest the report reads.
    private static List<DebtEntry> BuildDebtEntries(RulePassContext context)
    {
        HashSet<RuleTarget> hitDebtTargets = [.. context.Engine.HitDebtTargets];
        List<DebtEntry> result = [];
        foreach (ManifestRule rule in context.Manifest.Rules)
        {
            if (!rule.Debt)
            {
                continue;
            }

            foreach (RuleTarget target in rule.To)
            {
                bool stillOccurs = hitDebtTargets.Contains(target);
                string targetDisplay = TargetDisplay(target);
                result.Add(new DebtEntry(
                    From: rule.From,
                    Target: targetDisplay,
                    Reason: rule.Reason ?? string.Empty,
                    StillOccurs: stillOccurs));
            }
        }

        result.Sort(static (a, b) =>
        {
            int byFrom = string.CompareOrdinal(a.From, b.From);
            if (byFrom is not 0)
            {
                return byFrom;
            }

            return string.CompareOrdinal(a.Target, b.Target);
        });
        return result;
    }

    private static string TargetDisplay(RuleTarget target)
    {
        return target.Kind switch
        {
            RuleTargetKind.NamespacePattern => "N:" + target.Value,
            RuleTargetKind.PackagedSet => "@" + target.Value,
            _ => target.Value,
        };
    }
}
