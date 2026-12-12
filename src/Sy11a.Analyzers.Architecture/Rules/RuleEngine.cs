using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Analyzers.Architecture.Rules;

public sealed class RuleEngine
{
    private const string LayerDenyPrinciple = "layer-deny";

    private readonly ArchitectureManifest _manifest;
    private readonly Dictionary<string, ManifestLayer> _layers;
    private readonly Dictionary<string, ManifestModule> _modules;
    private readonly Dictionary<string, ManifestSet> _sets;
    private readonly ConcurrentDictionary<string, ManifestSet?> _packagedSets = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, NamespaceRules> _namespaceRules = new(StringComparer.Ordinal);
    // `ManifestRule` and `RuleTarget` are reference types whose default equality
    // is reference equality (the spec calls for reference identity, not record
    // equality; the default comparer gives us that for these types).
    private readonly ConcurrentDictionary<RuleTarget, byte> _hitDebtTargets = new();
    private readonly ConcurrentDictionary<ManifestRule, byte> _hitRules = new();
    private readonly ConcurrentDictionary<RuleTarget, byte> _hitTargets = new();

    public RuleEngine(ArchitectureManifest manifest)
    {
        _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        _layers = IndexByName(manifest.Layers, layer => layer.Name);
        _modules = IndexByName(manifest.Modules, module => module.Name);
        _sets = IndexByName(manifest.Sets, set => set.Name);
    }

    public IReadOnlyCollection<RuleTarget> HitDebtTargets
    {
        get
        {
            List<RuleTarget> targets = [with(_hitDebtTargets.Count), .. _hitDebtTargets.Keys];
            return targets;
        }
    }

    public IReadOnlyCollection<ManifestRule> HitRules
    {
        get
        {
            List<ManifestRule> rules = [with(_hitRules.Count), .. _hitRules.Keys];
            return rules;
        }
    }

    // Every target (debt or not) that allowed at least one use. The set is
    // populated by `Decide` whenever a target allows a use; the analyzer's
    // SYA0004 reads `HitDebtTargets`, the arch tool's SYA1102 reads this set.
    public IReadOnlyCollection<RuleTarget> HitTargets
    {
        get
        {
            List<RuleTarget> targets = [with(_hitTargets.Count), .. _hitTargets.Keys];
            return targets;
        }
    }

    public IEnumerable<ManifestRule> ApplicableRules(string sourceNamespace) =>
        _namespaceRules.GetOrAdd(sourceNamespace ?? string.Empty, source => BuildRules(source)).Rules;

    // True when the rule's `from` is `*` or names a layer or module matching one of
    // the namespaces that contain source types of this compilation (0003 "Stale debt").
    public bool FromMatchesAnyNamespace(string from, ImmutableArray<string> sourceNamespaces)
    {
        if (from is "*")
        {
            return true;
        }

        foreach (string source in sourceNamespaces)
        {
            if (RuleApplies(from, source ?? string.Empty))
            {
                return true;
            }
        }

        return false;
    }

    // Namespace-only decision for ProjectReference edges (0004 R-021, T05 step 1).
    // Same query shape as Decide but with no UsedSymbol: the target has a namespace and
    // zero or more containing type ids, denies are not consulted, and nothing is recorded
    // in HitRules/HitDebtTargets.
    public bool AllowsNamespace(string sourceNamespace, string targetNamespace, IReadOnlyCollection<string> targetTypeIds)
    {
        if (targetTypeIds is null)
        {
            throw new ArgumentNullException(nameof(targetTypeIds));
        }

        string source = sourceNamespace ?? string.Empty;
        string target = targetNamespace ?? string.Empty;

        if (string.Equals(source, target, StringComparison.Ordinal))
        {
            return true;
        }

        NamespaceRules rules = _namespaceRules.GetOrAdd(source, source2 => BuildRules(source2));
        foreach (ManifestRule rule in rules.Rules)
        {
            foreach (RuleTarget to in rule.To)
            {
                if (TargetAllowsNamespace(to, source, target, targetTypeIds))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public UseDecision Decide(string sourceNamespace, UsedSymbol used) =>
        Decide(sourceNamespace, used, reportDebtOnly: false);

    public UseDecision Decide(string sourceNamespace, UsedSymbol used, bool reportDebtOnly)
    {
        if (used is null)
        {
            throw new ArgumentNullException(nameof(used));
        }

        string source = sourceNamespace ?? string.Empty;
        NamespaceRules rules = _namespaceRules.GetOrAdd(source, source2 => BuildRules(source2));

        if (string.Equals(source, used.TargetNamespace, StringComparison.Ordinal))
        {
            return UseDecision.Allowed;
        }

        if (FirstDenial(rules, used) is { } denial)
        {
            return denial;
        }

        (bool allowed, bool anyNonDebtAllow, List<DebtEdge>? debtEdges) =
            CollectAllows(rules, source, used, reportDebtOnly);

        if (allowed)
        {
            return !reportDebtOnly || anyNonDebtAllow
                ? UseDecision.Allowed
                : UseDecision.DebtOnlyAllowed([.. debtEdges!]);
        }

        return UseDecision.NotAllowed(CollectPrinciples(rules.Rules));
    }

    private (bool allowed, bool anyNonDebtAllow, List<DebtEdge>? debtEdges) CollectAllows(
        NamespaceRules rules,
        string source,
        UsedSymbol used,
        bool reportDebtOnly)
    {
        List<DebtEdge>? debtEdges = null;
        bool allowed = false;
        bool anyNonDebtAllow = false;

        foreach (ManifestRule rule in rules.Rules)
        {
            foreach (RuleTarget target in rule.To)
            {
                if (!TargetAllows(target, source, used))
                {
                    continue;
                }

                allowed = true;
                _ = _hitRules.TryAdd(rule, 0);
                _ = _hitTargets.TryAdd(target, 0);
                if (rule.Debt)
                {
                    _ = _hitDebtTargets.TryAdd(target, 0);
                    if (reportDebtOnly)
                    {
                        debtEdges ??= [];
                        debtEdges.Add(new DebtEdge(rule, target));
                    }
                }
                else
                {
                    anyNonDebtAllow = true;
                }
            }
        }

        return (allowed, anyNonDebtAllow, debtEdges);
    }

    private static UseDecision? FirstDenial(NamespaceRules rules, UsedSymbol used)
    {
        foreach (DenySource denySource in rules.Denies)
        {
            foreach (DenyEntry entry in denySource.Entries)
            {
                if (entry.Matches(used))
                {
                    return UseDecision.Denied(entry.Id, denySource.Source, denySource.Principle);
                }
            }
        }

        return null;
    }

    private static ImmutableArray<string> CollectPrinciples(ImmutableArray<ManifestRule> rules)
    {
        List<string> principles = [];
        foreach (ManifestRule rule in rules)
        {
            if (!principles.Contains(rule.Principle))
            {
                principles.Add(rule.Principle);
            }
        }

        return [.. principles];
    }

    private NamespaceRules BuildRules(string source)
    {
        List<DenySource> denies = [];
        foreach (ManifestLayer layer in _manifest.Layers)
        {
            if (MatchesAny(layer.Namespaces, source))
            {
                denies.Add(new DenySource(
                    "layer '" + layer.Name + "'",
                    LayerDenyPrinciple,
                    ToDenyEntries(layer.Deny)));
            }
        }

        List<ManifestRule> rules = [];
        foreach (ManifestRule rule in _manifest.Rules)
        {
            if (!RuleApplies(rule.From, source))
            {
                continue;
            }

            rules.Add(rule);
            foreach (RuleTarget target in rule.To)
            {
                bool packaged = target.Kind is RuleTargetKind.PackagedSet;
                if (target.Kind is not (RuleTargetKind.Set or RuleTargetKind.PackagedSet)
                    || ResolveSet(target.Value, packaged) is not { } set)
                {
                    continue;
                }

                denies.Add(new DenySource(
                    packaged ? "@" + target.Value : "set '" + target.Value + "'",
                    rule.Principle,
                    ToDenyEntries(set.Deny)));
            }
        }

        return new NamespaceRules(
            [.. rules],
            [.. denies]);
    }

    private bool RuleApplies(string from, string source)
    {
        if (from is "*")
        {
            return true;
        }

        return (_layers.TryGetValue(from, out ManifestLayer? layer) && MatchesAny(layer.Namespaces, source))
            || (_modules.TryGetValue(from, out ManifestModule? module) && MatchesAny(module.Patterns, source));
    }

    private bool TargetAllows(RuleTarget target, string source, UsedSymbol used)
    {
        // Set/PackagedSet are the only kinds whose decision depends on the UsedSymbol's
        // type ids (a `T:` allow entry names a containing type), not just its target
        // namespace. Every other kind reduces to a namespace-only question and so
        // delegates to TargetAllowsNamespace (T05 step 0).
        if (target.Kind is RuleTargetKind.Set or RuleTargetKind.PackagedSet)
        {
            return ResolveSet(target.Value, target.Kind is RuleTargetKind.PackagedSet) is { } set
                && SetAllows(set, used);
        }

        return TargetAllowsNamespace(target, source, used.TargetNamespace, used.ContainingTypeIds);
    }

    // Mirror of TargetAllows for the namespace-only decision: the target is a namespace
    // (and a small set of containing type ids for set T: entries) rather than a UsedSymbol.
    private bool TargetAllowsNamespace(RuleTarget target, string source, string targetNamespace, IReadOnlyCollection<string> targetTypeIds)
    {
        return target.Kind switch
        {
            RuleTargetKind.Layer => LayerAllowsNamespace(target, targetNamespace),
            RuleTargetKind.Module => ModuleAllowsNamespace(target, targetNamespace),
            RuleTargetKind.Set or RuleTargetKind.PackagedSet => SetAllowsNamespace(target, targetNamespace, targetTypeIds),
            RuleTargetKind.NamespacePattern => NamespacePatternAllowsNamespace(target, targetNamespace),
            RuleTargetKind.ModulePlaceholder => ModulePlaceholderAllowsNamespace(source, targetNamespace),
            RuleTargetKind.OtherPlaceholder => OtherPlaceholderAllowsNamespace(source, targetNamespace),
            _ => false,
        };
    }

    private bool LayerAllowsNamespace(RuleTarget target, string targetNamespace)
    {
        return _layers.TryGetValue(target.Value, out ManifestLayer? layer)
            && MatchesAny(layer.Namespaces, targetNamespace);
    }

    private bool ModuleAllowsNamespace(RuleTarget target, string targetNamespace)
    {
        return _modules.TryGetValue(target.Value, out ManifestModule? module)
            && MatchesAny(module.Patterns, targetNamespace);
    }

    private bool SetAllowsNamespace(RuleTarget target, string targetNamespace, IReadOnlyCollection<string> targetTypeIds)
    {
        return ResolveSet(target.Value, packaged: target.Kind is RuleTargetKind.PackagedSet) is { } set
            && SetAccess.SetAllowsNamespace(set, targetNamespace, targetTypeIds);
    }

    private static bool NamespacePatternAllowsNamespace(RuleTarget target, string targetNamespace)
        => target.Pattern is { } pattern && pattern.Matches(targetNamespace);

    private bool ModulePlaceholderAllowsNamespace(string source, string targetNamespace)
    {
        foreach (ManifestModule candidate in _manifest.Modules)
        {
            if (MatchesAny(candidate.Patterns, source) && MatchesAny(candidate.Patterns, targetNamespace))
            {
                return true;
            }
        }

        return false;
    }

    private bool OtherPlaceholderAllowsNamespace(string source, string targetNamespace)
    {
        bool anyMatchesTarget = false;
        foreach (ManifestModule candidate in _manifest.Modules)
        {
            bool matchesTarget = MatchesAny(candidate.Patterns, targetNamespace);
            if (matchesTarget && MatchesAny(candidate.Patterns, source))
            {
                return false;
            }

            anyMatchesTarget |= matchesTarget;
        }

        return anyMatchesTarget;
    }

    private ManifestSet? ResolveSet(string name, bool packaged)
    {
        if (packaged)
        {
            return _packagedSets.GetOrAdd(name, static name => ManifestParser.TryGetPackagedSet(name, out ManifestSet? set) ? set : null);
        }

        return _sets.TryGetValue(name, out ManifestSet? found) ? found : null;
    }

    private static bool SetAllows(ManifestSet set, UsedSymbol used) => SetAccess.SetAllows(set, used);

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

    private static ImmutableArray<DenyEntry> ToDenyEntries(ImmutableArray<string> deny)
    {
        ImmutableArray<DenyEntry>.Builder builder = ImmutableArray.CreateBuilder<DenyEntry>(deny.Length);
        foreach (string id in deny)
        {
            builder.Add(CreateEntry(id));
        }

        return builder.ToImmutable();
    }

    private static DenyEntry CreateEntry(string id)
    {
        if (id.Length > 2 && id[0] is 'N' && id[1] is ':' && NamespacePattern.TryParse(id.Substring(2), out NamespacePattern? pattern))
        {
            return new DenyEntry(id, pattern);
        }

        return new DenyEntry(id, pattern: null);
    }

    private static Dictionary<string, T> IndexByName<T>(ImmutableArray<T> items, Func<T, string> name)
    {
        Dictionary<string, T> index = [with(StringComparer.Ordinal)];
        foreach (T item in items)
        {
            index[name(item)] = item;
        }

        return index;
    }

    private readonly struct DenyEntry
    {
        public DenyEntry(string id, NamespacePattern? pattern)
        {
            Id = id;
            Pattern = pattern;
        }

        public string Id { get; }

        private NamespacePattern? Pattern { get; }

        public bool Matches(UsedSymbol used) => SetAccess.DenyMatches(Id, Pattern, used);
    }

    private readonly struct DenySource
    {
        public DenySource(string source, string principle, ImmutableArray<DenyEntry> entries)
        {
            Source = source;
            Principle = principle;
            Entries = entries;
        }

        public string Source { get; }

        public string Principle { get; }

        public ImmutableArray<DenyEntry> Entries { get; }
    }

    private sealed class NamespaceRules
    {
        public NamespaceRules(
            ImmutableArray<ManifestRule> rules,
            ImmutableArray<DenySource> denies)
        {
            Rules = rules;
            Denies = denies;
        }

        public ImmutableArray<ManifestRule> Rules { get; }

        public ImmutableArray<DenySource> Denies { get; }
    }
}
