using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// Cross-project namespace cycles (case 0004 R-022, plan Shape 6 step 3).
// Tarjan (`CycleDetector`) over the cycle-edge list `SolutionUsesGatherer`
// produced (non-test projects, non-generated trees, cross-namespace only).
// One finding per strongly connected component whose internal edges come from
// more than one project — a single-project cycle is the analyzer's SYA0003,
// not this one (spec, plan S-2). In profile mode (`skipDebtCovered`) a
// component whose every internal edge is covered by debt — every use of the
// edge got a debt-only decision — is not a finding (case 0006 R-052).
internal static class NamespaceCycleChecks
{
    public static void Run(RulePassContext context, List<Finding> findings, bool skipDebtCovered = false)
    {
        ImmutableArray<EdgeUse> edgeUseOnly = [.. context.CycleEdges.Select(static e => e.Edge)];
        ImmutableArray<(ImmutableArray<string> Namespaces, Location Location)> components = CycleDetector.Find(edgeUseOnly, context.SourceNamespaces);
        foreach ((ImmutableArray<string> component, Location location) in components)
        {
            if (component.Length < 2)
            {
                continue;
            }

            HashSet<string> internalProjects = InternalProjects(context.CycleEdges, component);
            if (internalProjects.Count < 2)
            {
                continue;
            }

            if (skipDebtCovered && AllInternalEdgesDebtCovered(context.CycleEdges, component))
            {
                continue;
            }

            string rawPath = location.SourceTree?.FilePath ?? string.Empty;
            string relativePath = string.IsNullOrEmpty(rawPath)
                ? string.Empty
                : PathHelper.ToRepoRelative(rawPath, context.RepositoryRoot);
            findings.Add(new Finding(
                RuleId: "SYA1003",
                Level: "error",
                Message: FormatMessage(component, internalProjects),
                Path: relativePath,
                StartLine: location.GetLineSpan().StartLinePosition.Line + 1,
                StartColumn: location.GetLineSpan().StartLinePosition.Character + 1,
                EndLine: location.GetLineSpan().EndLinePosition.Line + 1,
                EndColumn: location.GetLineSpan().EndLinePosition.Character + 1,
                Projects: [.. internalProjects.Order(StringComparer.Ordinal)],
                TargetFrameworks: []));
        }
    }

    private static string FormatMessage(ImmutableArray<string> component, HashSet<string> internalProjects)
    {
        string projects = string.Join(", ", internalProjects.Order(StringComparer.Ordinal));
        string cycle = FormatCycle(component);
        return $"namespace cycle through projects {projects}: {cycle}";
    }

    // Same shape as CycleFinder.Find: the cycle repeats the first namespace so
    // the message closes the loop (spec: "X -> Y -> X").
    private static string FormatCycle(ImmutableArray<string> component)
    {
        List<string> parts = [.. component.Select(static ns => Display(ns))];
        parts.Add(Display(component[0]));
        return string.Join(" \u2192 ", parts);
    }

    private static string Display(string ns) => string.IsNullOrEmpty(ns) ? "<global>" : ns;

    // Profile mode (case 0006 R-052): an internal edge is covered by debt when
    // EVERY use of it got a debt-only decision; one non-debt-only use leaves
    // the edge uncovered. A component is skipped only when all of its internal
    // edges (From and To both in the component) are covered.
    private static bool AllInternalEdgesDebtCovered(IReadOnlyList<ProjectEdgeUse> cycleEdges, ImmutableArray<string> component)
    {
        HashSet<string> componentSet = new(component, StringComparer.Ordinal);
        foreach (ProjectEdgeUse edge in cycleEdges)
        {
            if (!componentSet.Contains(edge.Edge.From) || !componentSet.Contains(edge.Edge.To))
            {
                continue;
            }

            if (!edge.IsDebtOnly)
            {
                return false;
            }
        }

        return true;
    }

    // "Internal edges" = edges whose From and To are both in the component.
    // Returns the set of project assembly names that contributed at least one
    // internal edge (case 0004 R-022).
    private static HashSet<string> InternalProjects(IReadOnlyList<ProjectEdgeUse> cycleEdges, ImmutableArray<string> component)
    {
        HashSet<string> componentSet = new(component, StringComparer.Ordinal);
        HashSet<string> projects = [with(StringComparer.Ordinal)];
        foreach (ProjectEdgeUse edge in cycleEdges)
        {
            if (!componentSet.Contains(edge.Edge.From) || !componentSet.Contains(edge.Edge.To))
            {
                continue;
            }

            _ = projects.Add(edge.ProjectAssembly);
        }

        return projects;
    }
}