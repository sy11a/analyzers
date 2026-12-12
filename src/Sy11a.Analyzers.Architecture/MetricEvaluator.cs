using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Metrics;

namespace Sy11a.Analyzers.Architecture;

public static class MetricEvaluator
{
    public static ImmutableArray<string> Keys { get; } =
        [
            "cyclomatic_complexity",
            "maintainability_index",
            "class_coupling",
            "depth_of_inheritance",
        ];

    public static int ThresholdFor(string key, ISymbol symbol)
    {
        return key switch
        {
            "cyclomatic_complexity" => MetricThresholds.CyclomaticComplexity,
            "maintainability_index" => MetricThresholds.MaintainabilityIndex,
            "class_coupling" => symbol.Kind is SymbolKind.NamedType
                ? MetricThresholds.ClassCouplingNamedType
                : MetricThresholds.ClassCouplingMember,
            "depth_of_inheritance" => MetricThresholds.DepthOfInheritance,
            _ => throw new ArgumentOutOfRangeException(nameof(key), key, "unknown metric key"),
        };
    }

    public static ImmutableArray<MetricFinding> Evaluate(CodeMetricData root, IEnumerable<MetricDebtEntry> debtOfThisProject)
    {
        ImmutableArray<MetricRule> rules = Rules;
        Dictionary<string, MetricDebtEntry> entriesById = [with(StringComparer.Ordinal)];
        foreach (MetricDebtEntry entry in debtOfThisProject)
        {
            entriesById[entry.Symbol] = entry;
        }

        ImmutableArray<MetricFinding>.Builder findings = ImmutableArray.CreateBuilder<MetricFinding>();
        Dictionary<MetricDebtEntry, bool[]> handled = [];
        Walk(root, rules, entriesById, handled, findings);
        ReportUnmatchedDebt(rules, entriesById, handled, findings);
        return findings.ToImmutable();
    }

    // Same rule list; a separate walk without debt matching. Every (symbol,
    // metric) that has crossed `share` of its threshold is reported as a
    // `Watch` finding (case 0005 R-002 item 4: "metrics of touched symbols
    // at 80% of their threshold or more"). Over-threshold values are still
    // reported — they are at 100%, which is above 80% — so a symbol the
    // gate is already flagging stays in the list. `share` is the same
    // `PackPolicy.MetricWatchShare` value the pack passes in. `Evaluate`
    // is unchanged: this path does not match against debt.
    public static ImmutableArray<MetricFinding> Watch(CodeMetricData root, double share)
    {
        ImmutableArray<MetricRule> rules = Rules;
        ImmutableArray<MetricFinding>.Builder findings = ImmutableArray.CreateBuilder<MetricFinding>();
        // The share is rounded to an integer percent once per call (so the
        // boundary check stays exact across every (node, rule) pair):
        // `PackPolicy.MetricWatchShare = 0.8` -> `80`.
        int percent = (int)Math.Round(share * 100, MidpointRounding.AwayFromZero);
        WatchWalk(root, rules, percent, findings);
        return findings.ToImmutable();
    }

    // Per-symbol form of the same rules: produces one MetricValue per rule
    // that applies to the given node (Kinds matches and Value(node) is
    // non-null), with the rule's threshold and direction. Does NOT walk
    // node.Children, so the arch tool can compare head and base values
    // per symbol without re-implementing the rule table.
    public static ImmutableArray<MetricValue> ValuesOf(CodeMetricData node)
    {
        if (node is null)
        {
            throw new ArgumentNullException(nameof(node));
        }

        ImmutableArray<MetricRule> rules = Rules;
        ImmutableArray<MetricValue>.Builder builder = ImmutableArray.CreateBuilder<MetricValue>();
        for (int i = 0; i < rules.Length; i++)
        {
            if (!TryEvaluate(rules[i], node, out int value, out int threshold))
            {
                continue;
            }

            builder.Add(new MetricValue(rules[i].Key, value, threshold, rules[i].IsWorseWhenHigher));
        }

        return builder.ToImmutable();
    }

    // The shared head of the three rule loops (`ValuesOf`, `AnalyzeRule`,
    // `WatchForRule`): a rule applies to a node when its kind matches and
    // the rule's value is non-null; the threshold is resolved only then.
    private static bool TryEvaluate(MetricRule rule, CodeMetricData node, out int value, out int threshold)
    {
        if (!rule.Kinds.Contains(node.Symbol.Kind)
            || rule.Value(node) is not { } v)
        {
            value = 0;
            threshold = 0;
            return false;
        }

        value = v;
        threshold = rule.Threshold(node.Symbol);
        return true;
    }

    private static void Walk(
        CodeMetricData node,
        ImmutableArray<MetricRule> rules,
        Dictionary<string, MetricDebtEntry> entriesById,
        Dictionary<MetricDebtEntry, bool[]> handled,
        ImmutableArray<MetricFinding>.Builder findings)
    {
        bool[]? flags = null;
        MetricDebtEntry? entry = null;
        if (node.Symbol.GetDocumentationCommentId() is { Length: > 0 } documentationId
            && entriesById.TryGetValue(documentationId, out MetricDebtEntry? matched))
        {
            entry = matched;
            if (!handled.TryGetValue(matched, out flags))
            {
                flags = new bool[rules.Length];
                handled[matched] = flags;
            }
        }

        for (int i = 0; i < rules.Length; i++)
        {
            AnalyzeRule(node, i, rules[i], entry, flags, findings);
        }

        foreach (CodeMetricData child in node.Children)
        {
            Walk(child, rules, entriesById, handled, findings);
        }
    }

    private static void AnalyzeRule(
        CodeMetricData node,
        int ruleIndex,
        MetricRule rule,
        MetricDebtEntry? entry,
        bool[]? flags,
        ImmutableArray<MetricFinding>.Builder findings)
    {
        if (!TryEvaluate(rule, node, out int value, out int threshold))
        {
            return;
        }

        if (entry is not { } matchedEntry)
        {
            if (rule.IsWorse(value, threshold))
            {
                findings.Add(new MetricFinding(MetricFindingKind.OverThreshold, rule.Key, node.Symbol, entry: null, value, threshold, debt: null));
            }

            return;
        }

        flags![ruleIndex] = true;
        int? recorded = RecordedDebt(matchedEntry, rule.Key);
        if (recorded is not { } debt)
        {
            if (rule.IsWorse(value, threshold))
            {
                findings.Add(new MetricFinding(MetricFindingKind.OverThreshold, rule.Key, node.Symbol, matchedEntry, value, threshold, debt: null));
            }

            return;
        }

        if (!rule.IsWorse(value, threshold))
        {
            findings.Add(new MetricFinding(MetricFindingKind.DebtWithinThreshold, rule.Key, node.Symbol, matchedEntry, value, threshold, debt: null));
            return;
        }

        if (rule.IsWorseWhenHigher ? value > debt : value < debt)
        {
            findings.Add(new MetricFinding(MetricFindingKind.WorseThanDebt, rule.Key, node.Symbol, matchedEntry, value, threshold, debt));
        }
        else if (rule.IsWorseWhenHigher ? value < debt : value > debt)
        {
            findings.Add(new MetricFinding(MetricFindingKind.DebtTooHigh, rule.Key, node.Symbol, matchedEntry, value, threshold, debt));
        }
    }

    private static void ReportUnmatchedDebt(
        ImmutableArray<MetricRule> rules,
        Dictionary<string, MetricDebtEntry> entriesById,
        Dictionary<MetricDebtEntry, bool[]> handled,
        ImmutableArray<MetricFinding>.Builder findings)
    {
        foreach (KeyValuePair<string, MetricDebtEntry> pair in entriesById)
        {
            MetricDebtEntry entry = pair.Value;
            bool[]? flags = handled.TryGetValue(entry, out bool[]? value) ? value : null;
            for (int i = 0; i < rules.Length; i++)
            {
                if (RecordedDebt(entry, rules[i].Key) is null || flags?[i] is true)
                {
                    continue;
                }

                MetricFindingKind kind = flags is null
                    ? MetricFindingKind.DebtSymbolGone
                    : MetricFindingKind.DebtNotApplicable;
                findings.Add(new MetricFinding(kind, rules[i].Key, symbol: null, entry, value: 0, threshold: 0, debt: null));
            }
        }
    }

    private static int? RecordedDebt(MetricDebtEntry entry, string key)
    {
        return key switch
        {
            "cyclomatic_complexity" => entry.CyclomaticComplexity,
            "maintainability_index" => entry.MaintainabilityIndex,
            "class_coupling" => entry.ClassCoupling,
            _ => entry.DepthOfInheritance,
        };
    }

    private static void WatchWalk(
        CodeMetricData node,
        ImmutableArray<MetricRule> rules,
        int percent,
        ImmutableArray<MetricFinding>.Builder findings)
    {
        for (int i = 0; i < rules.Length; i++)
        {
            WatchForRule(node, rules[i], percent, findings);
        }

        foreach (CodeMetricData child in node.Children)
        {
            WatchWalk(child, rules, percent, findings);
        }
    }

    private static void WatchForRule(
        CodeMetricData node,
        MetricRule rule,
        int percent,
        ImmutableArray<MetricFinding>.Builder findings)
    {
        if (!TryEvaluate(rule, node, out int value, out int threshold))
        {
            return;
        }

        if (!WatchHitsAtOrWorseThanShare(rule.IsWorseWhenHigher, value, threshold, percent))
        {
            return;
        }

        findings.Add(new MetricFinding(MetricFindingKind.Watch, rule.Key, node.Symbol, entry: null, value, threshold, debt: null));
    }

    // Boundary check on integer percentages. `Watch` rounds `share` to a
    // percent once and passes the integer down, so the comparison is
    // exact whatever the share: a non-power-of-two share in double has
    // a ULP that pushes `share * threshold` either side of the boundary,
    // and a `Math.Ceiling` or `Math.Round` on the product can flip the
    // answer; the integer-percent form sidesteps that.
    //   - Higher-is-worse: a value counts when it has reached `percent`% of
    //     the threshold, i.e. `value * 100 >= percent * threshold` (for
    //     share=0.8, threshold=15: value=12 matches 12 >= 0.8 * 15).
    //   - Lower-is-worse (maintainability index): a value counts when it
    //     has crossed the watch band above the threshold, i.e.
    //     `value * percent <= threshold * 100`, equivalently
    //     `value <= threshold * 100 / percent` (for share=0.8,
    //     threshold=15: value <= 18; the integer percent keeps the two
    //     sides comparable without a divide).
    private static bool WatchHitsAtOrWorseThanShare(bool isWorseWhenHigher, int value, int threshold, int percent)
    {
        if (isWorseWhenHigher)
        {
            return value * 100 >= percent * threshold;
        }

        return value * percent <= threshold * 100;
    }

    private static ImmutableArray<MetricRule> Rules { get; } =
        [
            new MetricRule(
                key: "cyclomatic_complexity",
                kinds: [SymbolKind.Method],
                threshold: static _ => MetricThresholds.CyclomaticComplexity,
                value: static data => data.CyclomaticComplexity,
                isWorseWhenHigher: true),
            new MetricRule(
                key: "maintainability_index",
                kinds: [SymbolKind.Method, SymbolKind.NamedType, SymbolKind.Property, SymbolKind.Field, SymbolKind.Event],
                threshold: static _ => MetricThresholds.MaintainabilityIndex,
                value: static data => data.MaintainabilityIndex,
                isWorseWhenHigher: false),
            new MetricRule(
                key: "class_coupling",
                kinds: [SymbolKind.NamedType, SymbolKind.Method, SymbolKind.Property, SymbolKind.Field, SymbolKind.Event],
                threshold: static symbol => symbol.Kind is SymbolKind.NamedType
                    ? MetricThresholds.ClassCouplingNamedType
                    : MetricThresholds.ClassCouplingMember,
                value: static data => data.CoupledNamedTypes.Count,
                isWorseWhenHigher: true),
            new MetricRule(
                key: "depth_of_inheritance",
                kinds: [SymbolKind.NamedType],
                threshold: static _ => MetricThresholds.DepthOfInheritance,
                value: static data => data.DepthOfInheritance,
                isWorseWhenHigher: true),
        ];

    private sealed class MetricRule
    {
        public MetricRule(
            string key,
            ImmutableArray<SymbolKind> kinds,
            Func<ISymbol, int> threshold,
            Func<CodeMetricData, int?> value,
            bool isWorseWhenHigher)
        {
            Key = key;
            Kinds = kinds;
            Threshold = threshold;
            Value = value;
            IsWorseWhenHigher = isWorseWhenHigher;
        }

        public string Key { get; }

        public ImmutableArray<SymbolKind> Kinds { get; }

        public Func<ISymbol, int> Threshold { get; }

        public Func<CodeMetricData, int?> Value { get; }

        public bool IsWorseWhenHigher { get; }

        public bool IsWorse(int value, int threshold) => IsWorseWhenHigher ? value > threshold : value < threshold;
    }
}
