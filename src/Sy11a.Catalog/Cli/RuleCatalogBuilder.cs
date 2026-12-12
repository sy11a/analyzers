using System.Globalization;
using Microsoft.CodeAnalysis;
using Sy11a.Catalog.Analysis;
using Sy11a.Catalog.Model;

namespace Sy11a.Catalog.Cli;

internal static class RuleCatalogBuilder
{
    public static RuleCatalog Build(
        IReadOnlyList<LoadOutcome> outcomes,
        IReadOnlyDictionary<string, Decision> decisions,
        string sdkVersion,
        Source? sy11aAnalyzersSource)
    {
        OutcomeIndex index = IndexOutcomes(outcomes, sdkVersion, sy11aAnalyzersSource);
        List<RuleCandidate> candidates = CollectCandidates(outcomes, decisions, index);
        IReadOnlyList<RuleEntry> ordered = DeduplicateAndOrder(candidates);
        IReadOnlyDictionary<string, int> perPackage = CountPerPackage(ordered);
        return new RuleCatalog(ordered, perPackage, [.. index.Skipped]);
    }

    private readonly record struct OutcomeIndex(
        Dictionary<LoadOutcome, Source> PerOutcome,
        Dictionary<string, Dictionary<string, (bool HasFixAll, bool HasFix)>> FixableByPackage,
        SortedSet<string> Skipped);

    private static OutcomeIndex IndexOutcomes(IReadOnlyList<LoadOutcome> outcomes, string sdkVersion, Source? sy11aAnalyzersSource)
    {
        Dictionary<LoadOutcome, Source> perOutcome = [];
        Dictionary<string, Dictionary<string, (bool HasFixAll, bool HasFix)>> fixableByPackage = [with(StringComparer.Ordinal)];
        SortedSet<string> skipped = [with(StringComparer.Ordinal)];

        foreach (LoadOutcome outcome in outcomes)
        {
            Source source;
            try
            {
                source = SourceIdentifier.Identify(outcome.AssemblyPath, sdkVersion, sy11aAnalyzersSource);
            }
            catch (Exception ex) when (SourceIdentifier.IsSourceIdentificationFailure(ex))
            {
                Console.Error.WriteLine("warning: " + ex.Message);
                continue;
            }
            perOutcome[outcome] = source;

            foreach (string skippedName in outcome.SkippedTypeNames)
            {
                if (!string.IsNullOrEmpty(skippedName))
                {
                    _ = skipped.Add(skippedName);
                }
            }

            if (!fixableByPackage.TryGetValue(source.Package, out Dictionary<string, (bool HasFixAll, bool HasFix)>? fixableById))
            {
                fixableById = [with(StringComparer.Ordinal)];
                fixableByPackage[source.Package] = fixableById;
            }

            foreach (CodeFixInfo codeFix in outcome.CodeFixes)
            {
                foreach (string fixId in codeFix.FixableDiagnosticIds)
                {
                    if (string.IsNullOrEmpty(fixId))
                    {
                        continue;
                    }

                    bool hasFixAll = codeFix.FixAllProvider;
                    if (fixableById.TryGetValue(fixId, out (bool HasFixAll, bool HasFix) existing))
                    {
                        fixableById[fixId] = (existing.HasFixAll || hasFixAll, true);
                    }
                    else
                    {
                        fixableById[fixId] = (hasFixAll, true);
                    }
                }
            }
        }

        return new OutcomeIndex(perOutcome, fixableByPackage, skipped);
    }

    private sealed record RuleCandidate(string TypeName, int Ordinal, RuleEntry Entry);

    private static List<RuleCandidate> CollectCandidates(
        IReadOnlyList<LoadOutcome> outcomes,
        IReadOnlyDictionary<string, Decision> decisions,
        OutcomeIndex index)
    {
        List<RuleCandidate> candidates = [];
        foreach (LoadOutcome outcome in outcomes)
        {
            if (!index.PerOutcome.TryGetValue(outcome, out Source? source))
            {
                continue;
            }
            _ = index.FixableByPackage.TryGetValue(source.Package, out Dictionary<string, (bool HasFixAll, bool HasFix)>? fixableById);

            AppendCandidatesForOutcome(outcome, source, decisions, fixableById, candidates);
        }
        return candidates;
    }

    private static void AppendCandidatesForOutcome(
        LoadOutcome outcome,
        Source source,
        IReadOnlyDictionary<string, Decision> decisions,
        Dictionary<string, (bool HasFixAll, bool HasFix)>? fixableById,
        List<RuleCandidate> candidates)
    {
        Dictionary<string, int> ordinalByType = [with(StringComparer.Ordinal)];
        foreach (AnalyzerInfo analyzer in outcome.Analyzers.OrderBy(a => a.TypeName, StringComparer.Ordinal))
        {
            if (!ordinalByType.TryGetValue(analyzer.TypeName, out int ordinal))
            {
                ordinal = 0;
            }

            foreach (DiagnosticDescriptor descriptor in analyzer.Descriptors)
            {
                if (descriptor is null)
                {
                    continue;
                }

                if (descriptor.Id.StartsWith("CS", StringComparison.Ordinal)
                    || descriptor.Id.StartsWith("BC", StringComparison.Ordinal))
                {
                    continue;
                }

                Decision decision = decisions.TryGetValue(descriptor.Id, out Decision? d)
                    ? d
                    : new Decision(GlobalConfigPolicy.ErrorSeverity, Reason: null);

                bool hasCodeFix = false;
                bool fixAll = false;
                if (fixableById is not null && fixableById.TryGetValue(descriptor.Id, out (bool HasFixAll, bool HasFix) fixInfo) && fixInfo.HasFix)
                {
                    hasCodeFix = true;
                    fixAll = fixInfo.HasFixAll;
                }

                RuleEntry entry = new(
                    Id: descriptor.Id,
                    Package: source.Package,
                    Title: descriptor.Title.ToString(CultureInfo.InvariantCulture),
                    Category: descriptor.Category,
                    Description: descriptor.Description.ToString(CultureInfo.InvariantCulture),
                    HelpUri: descriptor.HelpLinkUri,
                    DefaultSeverity: descriptor.DefaultSeverity.ToString(),
                    EnabledByDefault: descriptor.IsEnabledByDefault,
                    HasCodeFix: hasCodeFix,
                    FixAll: fixAll,
                    Decision: decision);

                candidates.Add(new RuleCandidate(analyzer.TypeName, ordinal, entry));
                ordinalByType[analyzer.TypeName] = ordinal + 1;
            }
        }
    }

    private static IReadOnlyList<RuleEntry> DeduplicateAndOrder(List<RuleCandidate> candidates)
    {
        var byIdPackage = candidates
            .GroupBy(c => (c.Entry.Id, c.Entry.Package))
            .Select(g => new
            {
                g.Key.Id,
                g.Key.Package,
                First = g.OrderBy(x => x.TypeName, StringComparer.Ordinal)
                         .ThenBy(x => x.Ordinal)
                         .First(),
            })
            .ToList();

        List<RuleEntry> result = [];
        foreach (var pair in byIdPackage
                     .OrderBy(p => p.Id, StringComparer.Ordinal)
                     .ThenBy(p => p.Package, StringComparer.Ordinal))
        {
            result.Add(pair.First.Entry);
        }
        return result;
    }

    private static IReadOnlyDictionary<string, int> CountPerPackage(IReadOnlyList<RuleEntry> ordered)
    {
        Dictionary<string, int> perPackage = [with(StringComparer.Ordinal)];
        foreach (RuleEntry entry in ordered)
        {
            perPackage[entry.Package] = perPackage.TryGetValue(entry.Package, out int count) ? count + 1 : 1;
        }
        return perPackage;
    }
}