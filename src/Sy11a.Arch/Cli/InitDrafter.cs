using System.Collections.Immutable;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Arch.Cli;

internal static class InitDrafter
{
    // `profileMode` is true when `sy11a-arch init --workspace` runs (case 0006
    // R-050a): the drafter does not refuse on a namespace cycle, and every
    // internal edge of every cycle is recorded as a `debt: true` rule with the
    // reason `namespace cycle (init)` instead of being allowed by an ordinary
    // rule. Normal mode keeps 0003 R-070's cycle failure (operator 2026-10-12:
    // "a namespace cycle cannot be recorded as debt" for owned repositories).
    //
    // `repositoryRoot` is the repository the draft belongs to; it is the
    // boundary of the depth of inheritance (the walk stops at the first
    // base from outside the repository, the rule the analyzer applies).
    // It is null when the caller does not know it: the boundary is then
    // unknown and every base is walked, as before the boundary existed.
    public static async Task<DraftOutcome> DraftAsync(LoadedSolution loaded, bool profileMode, CancellationToken cancellationToken, string? repositoryRoot = null)
    {
        ArgumentNullException.ThrowIfNull(loaded);

        UseCollection uses = await Task.Run(() => UseCollector.Gather(loaded, cancellationToken), cancellationToken).ConfigureAwait(false);

        IReadOnlyList<ImmutableArray<string>> components = CycleFinder.Components(uses.Edges, uses.SourceNamespaces);
        IReadOnlyList<string> cycles = CycleFinder.Format(components);
        if (cycles.Count > 0 && !profileMode)
        {
            return new DraftOutcome.CycleFailure(cycles);
        }

        ManifestSet? coreSet = ManifestParser.TryGetPackagedSet(ManifestParser.CorePackagedSet, out ManifestSet? cset) ? cset : null;
        ManifestSet? hostSet = ManifestParser.TryGetPackagedSet(ManifestParser.HostPackagedSet, out ManifestSet? hset) ? hset : null;

        SortedSet<string> layerNamespaces = new(uses.SourceNamespaces, StringComparer.Ordinal);
        foreach (Use use in uses.Uses)
        {
            if (use.Used.TargetNamespace.Length is 0)
            {
                _ = layerNamespaces.Add(string.Empty);
                break;
            }
        }

        IReadOnlyList<LayerSpec> layers = LayerBuilder.Build(layerNamespaces);
        IReadOnlyList<RuleSpec> rules = RuleBuilder.Build(uses.Uses, layers, coreSet, hostSet);

        if (cycles.Count > 0)
        {
            rules = ApplyCycleDebtRules(rules, layers, FindCycleEdges(uses.Edges, components));
        }

        IReadOnlyList<MetricDebtDraftEntry> debt = await Task.Run(() => MetricDebtBuilder.Collect(loaded, repositoryRoot, cancellationToken), cancellationToken).ConfigureAwait(false);

        return new DraftOutcome.Ok(new InitDraft(layers, rules, debt, cycles), uses.Uses);
    }

    // Every (from, to) pair whose two namespaces lie in the same strongly
    // connected component of size > 1: the edges of the drafter's cycles.
    // The components come from the one Tarjan pass the drafter already ran
    // over the edges it collected.
    private static HashSet<(string From, string To)> FindCycleEdges(IReadOnlyList<EdgeUse> edges, IReadOnlyList<ImmutableArray<string>> components)
    {
        HashSet<(string, string)> cycleEdges = [];
        foreach (ImmutableArray<string> component in components)
        {
            HashSet<string> members = new(component, StringComparer.Ordinal);
            foreach (EdgeUse edge in edges)
            {
                if (members.Contains(edge.From) && members.Contains(edge.To))
                {
                    _ = cycleEdges.Add((edge.From, edge.To));
                }
            }
        }

        return cycleEdges;
    }

    // Rebuilds the rule list so every cycle edge is covered by exactly one
    // debt rule: the cycle edge's target layer is removed from the ordinary
    // rule (if it was there) and a sibling debt rule with the same From,
    // `debt: true` and `reason: namespace cycle (init)` is added. The sort
    // inside `InitYamlWriter.AppendRules` keeps the two rules adjacent and
    // the ordinary rule first. Edges whose target layer is not in the
    // ordinary rule's `to` list (because some other layer replaced it via
    // ApplyPackagedSet, or because it is not a layer at all) still get a
    // debt rule so the cycle is fully covered; InitSelfCheck then sees no
    // SYA0003.
    private static List<RuleSpec> ApplyCycleDebtRules(
        IReadOnlyList<RuleSpec> rules,
        IReadOnlyList<LayerSpec> layers,
        HashSet<(string From, string To)> cycleEdges)
    {
        Dictionary<string, SortedSet<string>> cycleBySource = CycleTargetsBySource(layers, cycleEdges);
        if (cycleBySource.Count is 0)
        {
            return [.. rules];
        }

        List<RuleSpec> result = [with(rules.Count + cycleBySource.Count)];
        HashSet<string> emittedSources = [with(StringComparer.Ordinal)];
        foreach (RuleSpec rule in rules)
        {
            if (!cycleBySource.TryGetValue(rule.From, out SortedSet<string>? cycleTargets))
            {
                result.Add(rule);
                continue;
            }

            _ = emittedSources.Add(rule.From);
            if (WithoutCycleTargets(rule, cycleTargets) is { } trimmed)
            {
                result.Add(trimmed);
            }

            result.Add(new RuleSpec(rule.From, [.. cycleTargets], Debt: true, Reason: "namespace cycle (init)"));
        }

        AppendUnvisitedSources(cycleBySource, emittedSources, result);
        return result;
    }

    // The cycle edges grouped by source layer, targets sorted ordinal so the
    // draft stays deterministic. Edges whose endpoint namespace is not in any
    // drafted layer are skipped (defensive — the layer index covers every
    // source namespace the detector restricts to).
    private static Dictionary<string, SortedSet<string>> CycleTargetsBySource(
        IReadOnlyList<LayerSpec> layers,
        HashSet<(string From, string To)> cycleEdges)
    {
        Dictionary<string, string> nsToLayer = [with(StringComparer.Ordinal)];
        foreach (LayerSpec layer in layers)
        {
            _ = nsToLayer.TryAdd(layer.Namespace, layer.Name);
        }

        Dictionary<string, SortedSet<string>> cycleBySource = [with(StringComparer.Ordinal)];
        foreach ((string fromNs, string toNs) in cycleEdges)
        {
            if (!nsToLayer.TryGetValue(fromNs, out string? fromLayer)
                || !nsToLayer.TryGetValue(toNs, out string? toLayer))
            {
                continue;
            }

            StringSetIndex.Add(cycleBySource, fromLayer, toLayer, static () => [with(StringComparer.Ordinal)]);
        }

        return cycleBySource;
    }

    // The ordinary rule with the cycle targets removed; null when nothing
    // remains, in which case the debt rule fully replaces it.
    private static RuleSpec? WithoutCycleTargets(RuleSpec rule, SortedSet<string> cycleTargets)
    {
        List<string> remaining = [];
        foreach (string target in rule.To)
        {
            if (!cycleTargets.Contains(target))
            {
                remaining.Add(target);
            }
        }

        return remaining.Count > 0 ? rule with { To = remaining } : null;
    }

    // A cycle edge whose source layer has no drafted rule at all (the loop in
    // ApplyCycleDebtRules only visits existing rules, and RuleBuilder skips a
    // layer with no ordinary targets) still gets its debt rule so every cycle
    // edge is covered. Ordinal order over the remaining sources keeps the
    // draft deterministic.
    private static void AppendUnvisitedSources(
        Dictionary<string, SortedSet<string>> cycleBySource,
        HashSet<string> emittedSources,
        List<RuleSpec> result)
    {
        foreach (string fromLayer in cycleBySource.Keys.Order(StringComparer.Ordinal))
        {
            if (!emittedSources.Contains(fromLayer))
            {
                result.Add(new RuleSpec(fromLayer, [.. cycleBySource[fromLayer]], Debt: true, Reason: "namespace cycle (init)"));
            }
        }
    }
}
