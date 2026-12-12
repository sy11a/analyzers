using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Arch.Cli;

// One rule per layer that has uses with S != T. Targets are layered
// (layers, packaged sets, then N: namespaces) so the parser accepts the
// draft and the self-check passes.
internal static class RuleBuilder
{
    public static IReadOnlyList<RuleSpec> Build(IReadOnlyList<Use> uses, IReadOnlyList<LayerSpec> layers, ManifestSet? coreSet, ManifestSet? hostSet)
    {
        ArgumentNullException.ThrowIfNull(uses);
        ArgumentNullException.ThrowIfNull(layers);

        Dictionary<string, string> layerByNamespace = BuildLayerIndex(layers);
        Dictionary<string, List<Use>> usesByLayer = GroupUsesByLayer(uses, layerByNamespace);
        List<RuleSpec> rules = [];

        foreach (LayerSpec layer in layers)
        {
            if (!usesByLayer.TryGetValue(layer.Name, out List<Use>? layerUses) || layerUses.Count is 0)
            {
                continue;
            }

            SortedSet<string> targets = CollectTargets(layer, layerUses, layerByNamespace);
            List<Use> externalUses = [.. layerUses.Where(ExternalUse(layerByNamespace))];

            ApplyPackagedSet(externalUses, layerUses, coreSet, hostSet, targets);

            if (targets.Count is 0)
            {
                continue;
            }

            rules.Add(new RuleSpec(layer.Name, targets.ToArray()));
        }

        return rules;
    }

    private static Dictionary<string, string> BuildLayerIndex(IReadOnlyList<LayerSpec> layers)
    {
        Dictionary<string, string> index = [with(StringComparer.Ordinal)];
        foreach (LayerSpec layer in layers)
        {
            _ = index.TryAdd(layer.Namespace, layer.Name);
        }

        return index;
    }

    private static Dictionary<string, List<Use>> GroupUsesByLayer(IReadOnlyList<Use> uses, Dictionary<string, string> layerByNamespace)
    {
        Dictionary<string, List<Use>> groups = [with(StringComparer.Ordinal)];
        foreach (Use use in uses)
        {
            if (!layerByNamespace.TryGetValue(use.SourceNamespace, out string? layerName))
            {
                continue;
            }

            if (!groups.TryGetValue(layerName, out List<Use>? list))
            {
                list = [];
                groups[layerName] = list;
            }

            list.Add(use);
        }

        return groups;
    }

    private static SortedSet<string> CollectTargets(LayerSpec layer, List<Use> layerUses, Dictionary<string, string> layerByNamespace)
    {
        SortedSet<string> targets = [with(StringComparer.Ordinal)];
        foreach (Use use in layerUses)
        {
            if (layerByNamespace.TryGetValue(use.Used.TargetNamespace, out string? internalLayer))
            {
                if (!string.Equals(internalLayer, layer.Name, StringComparison.Ordinal))
                {
                    _ = targets.Add(internalLayer);
                }
            }
            else
            {
                _ = targets.Add("N:" + use.Used.TargetNamespace);
            }
        }

        return targets;
    }

    private static Func<Use, bool> ExternalUse(Dictionary<string, string> layerByNamespace)
        => use => !layerByNamespace.ContainsKey(use.Used.TargetNamespace);

    // Apply the packaged-set preference (Shape 4 step 5, T03 review).
    // X is the layer's external uses; denies are checked across all
    // of the layer's uses (internal + external). `hostOnly` is true
    // when at least one use in X is allowed by @dotnet-host and not
    // by @dotnet-core; `hostAny` is true when at least one use in X
    // is allowed by @dotnet-host. ChoosePackagedSet picks the
    // smallest set that covers the layer without denying a use,
    // else `None` so this method emits `N:` targets.
    private static void ApplyPackagedSet(IReadOnlyList<Use> externalUses, IReadOnlyList<Use> layerUses, ManifestSet? coreSet, ManifestSet? hostSet, SortedSet<string> targets)
    {
        ChosenSet chosen = ChoosePackagedSet(externalUses, layerUses, coreSet, hostSet);
        if (chosen is not (ChosenSet.Core or ChosenSet.Host))
        {
            return;
        }

        ManifestSet set = chosen is ChosenSet.Host ? hostSet! : coreSet!;
        string setLabel = chosen is ChosenSet.Host ? "@dotnet-host" : "@dotnet-core";

        foreach (string target in targets.Where(t => t.StartsWith("N:", StringComparison.Ordinal)).ToArray())
        {
            _ = targets.Remove(target);
        }

        _ = targets.Add(setLabel);
        foreach (Use use in externalUses)
        {
            if (!SetAccess.SetAllows(set, use.Used))
            {
                _ = targets.Add("N:" + use.Used.TargetNamespace);
            }
        }
    }

    private static ChosenSet ChoosePackagedSet(IReadOnlyList<Use> externalUses, IReadOnlyList<Use> layerUses, ManifestSet? coreSet, ManifestSet? hostSet)
    {
        if (hostSet is null && coreSet is null)
        {
            return ChosenSet.None;
        }

        LayerSetFlags flags = ComputeSetFlags(externalUses, layerUses, coreSet, hostSet);

        // Pick the smallest set that covers the layer without denying a
        // use, else None so ApplyPackagedSet emits N: targets:
        //   1. host when at least one external use is allowed only by
        //      host (HostOnly) and host denies nothing in the layer;
        //   2. core when at least one external use is allowed by core
        //      and core denies nothing in the layer;
        //   3. host when at least one external use is allowed by host
        //      and host denies nothing (covers "core denies, host does not").
        if (SetCovers(hostSet, flags.HostOnly, flags.HostDenied))
        {
            return ChosenSet.Host;
        }

        if (SetCovers(coreSet, flags.CoreAny, flags.CoreDenied))
        {
            return ChosenSet.Core;
        }

        if (SetCovers(hostSet, flags.HostAny, flags.HostDenied))
        {
            return ChosenSet.Host;
        }

        return ChosenSet.None;
    }

    private readonly record struct LayerSetFlags(bool HostOnly, bool CoreAny, bool HostAny, bool HostDenied, bool CoreDenied);

    // Per-external-use: `HostOnly |= host.Allows(u) && !core.Allows(u)`,
    // `HostAny |= host.Allows(u)`, `CoreAny |= core.Allows(u)`.
    // A host-only superset use flips the choice from core to host
    // (T03 review finding 2); `HostAny` covers the "core denies,
    // host does not" case so we don't fall through to `None`
    // when @dotnet-host would cover the layer without denying it.
    // Denies span all of the layer's uses, internal or external
    // (spec step 5): no match wins the set; any match blocks it.
    private static LayerSetFlags ComputeSetFlags(IReadOnlyList<Use> externalUses, IReadOnlyList<Use> layerUses, ManifestSet? coreSet, ManifestSet? hostSet)
    {
        bool hostOnly = false;
        bool coreAny = false;
        bool hostAny = false;
        bool hostDenied = false;
        bool coreDenied = false;

        foreach (Use use in externalUses)
        {
            if (Allows(hostSet, use) && !Allows(coreSet, use))
            {
                hostOnly = true;
            }

            if (Allows(coreSet, use))
            {
                coreAny = true;
            }

            if (Allows(hostSet, use))
            {
                hostAny = true;
            }
        }

        foreach (Use use in layerUses)
        {
            if (Denies(hostSet, use))
            {
                hostDenied = true;
            }

            if (Denies(coreSet, use))
            {
                coreDenied = true;
            }
        }

        return new LayerSetFlags(hostOnly, coreAny, hostAny, hostDenied, coreDenied);
    }

    private static bool Allows(ManifestSet? set, Use use) => set is not null && SetAccess.SetAllows(set, use.Used);

    private static bool Denies(ManifestSet? set, Use use) => set is not null && SetAccess.SetDeniesMatch(set, use.Used);

    private static bool SetCovers(ManifestSet? set, bool hasAny, bool hasDenied)
        => set is not null && hasAny && !hasDenied;

    private enum ChosenSet
    {
        None,
        Core,
        Host,
    }
}
