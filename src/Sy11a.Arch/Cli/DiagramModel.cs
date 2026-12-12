using System.Collections.Immutable;
using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Arch.Cli;

// One namespace -> (module, layer) lookup. The module diagram uses modules
// as nodes (and free layers as their own nodes); a namespace belongs to the
// first module whose patterns match it; if no module matches, to the first
// layer whose patterns match it. A layer that matches any module's patterns
// "lives in" that module; a layer that matches none is a "free layer" and
// gets its own node at the module level. Layers of a chosen module become
// nodes at layer granularity for the per-module subgraph.
internal sealed class DiagramModel
{
    public DiagramModel(
        ImmutableArray<ManifestModule> modules,
        ImmutableArray<ManifestLayer> layers,
        Dictionary<string, string> layerOwningModule)
    {
        Modules = modules;
        Layers = layers;
        LayerOwningModule = layerOwningModule;
    }

    public ImmutableArray<ManifestModule> Modules { get; }

    public ImmutableArray<ManifestLayer> Layers { get; }

    public Dictionary<string, string> LayerOwningModule { get; }

    public static DiagramModel Build(ArchitectureManifest manifest)
    {
        Dictionary<string, string> owningModule = [with(StringComparer.Ordinal)];
        foreach (ManifestLayer layer in manifest.Layers)
        {
            string? owner = FirstMatchingPattern(layer, manifest.Modules);
            if (owner is not null)
            {
                owningModule[layer.Name] = owner;
            }
        }

        return new DiagramModel(manifest.Modules, manifest.Layers, owningModule);
    }

    // Non-collapsing lookup: a namespace that matches a layer pattern
    // (owned or free) is resolved to the layer name; only a namespace that
    // matches a module pattern but no layer pattern is resolved to the
    // module name. Layers are the more specific unit (case 0004 R-019),
    // so they are tried first; this keeps a namespace that names both a
    // layer and its owning module (Billing.BillingDomain lives under
    // module Billing and layer BillingDomain) on the layer in the module
    // diagram too, and lets the focus-aware mapping in `EdgeTables`
    // collapse the owned layer to the module outside the focused view.
    public string? ResolveLayerOrModule(string ns)
    {
        foreach (ManifestLayer layer in Layers)
        {
            if (MatchesAny(layer.Namespaces, ns))
            {
                return layer.Name;
            }
        }

        foreach (ManifestModule module in Modules)
        {
            if (MatchesAny(module.Patterns, ns))
            {
                return module.Name;
            }
        }

        return null;
    }

    public IReadOnlyList<string> LayersOfModule(string moduleName)
    {
        List<string> result = [];
        foreach (ManifestLayer layer in Layers)
        {
            if (LayerOwningModule.TryGetValue(layer.Name, out string? owner)
                && string.Equals(owner, moduleName, StringComparison.Ordinal))
            {
                result.Add(layer.Name);
            }
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    // The set of unit names (layers or modules) a pack considers touched
    // for a given set of namespaces: the layer or module each namespace
    // resolves to, plus the owning module of every touched layer. The
    // module entry makes a rule whose `from` is a module show when one
    // of that module's layers is touched (R-002 item 1). Namespaces that
    // match no layer and no module (e.g. an unrelated test namespace)
    // are dropped; the empty string (global namespace) is dropped too.
    public HashSet<string> TouchedUnitsFor(IEnumerable<string> namespaces)
    {
        HashSet<string> result = [with(StringComparer.Ordinal)];
        foreach (string ns in namespaces)
        {
            string? unit = ResolveLayerOrModule(ns);
            if (unit is null)
            {
                continue;
            }

            _ = result.Add(unit);
            if (LayerOwningModule.TryGetValue(unit, out string? owner))
            {
                _ = result.Add(owner);
            }
        }

        return result;
    }

    private static string? FirstMatchingPattern(ManifestLayer layer, ImmutableArray<ManifestModule> modules)
    {
        foreach (ManifestModule module in modules)
        {
            foreach (NamespacePattern modulePattern in module.Patterns)
            {
                foreach (NamespacePattern layerPattern in layer.Namespaces)
                {
                    if (PatternsIntersect(modulePattern, layerPattern))
                    {
                        return module.Name;
                    }
                }
            }
        }

        return null;
    }

    private static bool PatternsIntersect(NamespacePattern a, NamespacePattern b)
    {
        // Two patterns are "intersecting" when at least one concrete
        // namespace matches both. Patterns are either exact (`Foo.Bar.Baz`)
        // or trailing-wildcard subtrees (`Foo.Bar.*`), with a possible
        // `*` at any segment. We over-approximate: any time both patterns
        // agree on the literal segments they both name, they can match a
        // common namespace.
        string[] sa = a.Pattern.Split('.');
        string[] sb = b.Pattern.Split('.');
        int common = Math.Min(sa.Length, sb.Length);
        for (int i = 0; i < common; i++)
        {
            if (sa[i] is "*" || sb[i] is "*")
            {
                return true;
            }

            if (!string.Equals(sa[i], sb[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesAny(ImmutableArray<NamespacePattern> patterns, string ns)
    {
        foreach (NamespacePattern pattern in patterns)
        {
            if (pattern.Matches(ns))
            {
                return true;
            }
        }

        return false;
    }
}
