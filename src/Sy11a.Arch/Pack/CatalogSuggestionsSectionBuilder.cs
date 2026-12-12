using Sy11a.Arch.Catalog;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// Section 4 of the review pack, "Catalog suggestions" (case 0005 P4, R-034):
// one item per (catalog entry, smell that holds on a touched target).
// Line `- <entry id>: <smell> on <target>`, name
// `catalog/<entry id>/<smell>/<target>`; items sort by name, ordinal.
//
// A `rule` smell (SYA0101 to SYA0104) holds on a touched symbol with
// a metric finding at or over its threshold (SYA1201 is not evaluated
// here: `pack --diff` runs only the advisory jscpd run). An `advisory:
// type3-clone` smell holds once per advisory clone, and `advisory:
// structural-candidate` once per structural candidate. Names go through
// `AdvisorySectionBuilder.CloneName` and `ReuseSectionBuilder.CandidateName`.
//
// No suggestion: one item `- no catalog entry applies`, named
// `catalog/none`. Profile mode (case 0006 R-050 to R-062): same
// logic; suggestions are advisory, never gate.
internal static class CatalogSuggestionsSectionBuilder
{
    private const string NoneName = "catalog/none";

    private const string NoneLine = "- no catalog entry applies";

    private const string Type3CloneSmell = "type3-clone";

    private const string StructuralCandidateSmell = "structural-candidate";

    public static PackSection Build(
        PackDiffInputs inputs,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        HashSet<(string DocId, string Project, string Key)> metricHits = CollectMetricHits(inputs.Loaded, inputs.Touched, inputs.RepositoryRoot, cancellationToken);

        List<PackItem> items = [];
        foreach (CatalogEntry entry in inputs.CatalogEntries)
        {
            AddRuleSuggestions(items, entry, metricHits);
            AddAdvisorySuggestions(items, entry, inputs.AdvisoryClones, inputs.StructuralCandidates);
        }

        if (items.Count is 0)
        {
            return new PackSection("Catalog suggestions", [new PackItem(NoneName, NoneLine)]);
        }

        PackItems.SortByName(items);
        return new PackSection("Catalog suggestions", items);
    }

    // The (doc id, project, metric key) triples the touched set has at
    // or over its threshold, computed through `MetricWatchBuilder.Watch`
    // with share 1.0 (over-threshold only; 80 % watch-band findings do
    // not trigger a suggestion). Project and symbol id filters follow
    // `MetricsSectionBuilder.Build`. The project is carried so the
    // `<doc id> (<project>)` target the rule-smell branch prints is
    // unambiguous when two projects declare the same doc id.
    //
    // `repositoryRoot` is the repository the measurement belongs to: the
    // depth of inheritance stops at the first base from outside it, the
    // same rule the analyzer applies.
    private static HashSet<(string DocId, string Project, string Key)> CollectMetricHits(
        LoadedSolution loaded,
        TouchedSet touched,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        HashSet<(string DocId, string Project, string Key)> hits = [];
        if (touched.TouchedSymbolIds.Count is 0 || touched.TouchedProjectNames.Count is 0)
        {
            return hits;
        }

        foreach (MetricWatchBuilder.Entry entry in MetricWatchBuilder.Watch(
            loaded,
            touched.TouchedProjectNames,
            share: 1.0,
            repositoryRoot,
            cancellationToken))
        {
            if (!touched.TouchedSymbolIds.Contains(entry.DocumentationId))
            {
                continue;
            }

            hits.Add((entry.DocumentationId, entry.Project, entry.Key));
        }

        return hits;
    }

    // One suggestion per (entry, rule smell) that hits a touched
    // symbol. Several findings for the same symbol and rule (e.g.
    // type and member coupling) collapse to one suggestion, so the
    // tuple set above is the dedupe key. SYA1201 is skipped here:
    // `pack --diff` does not run the gate SYA1201 emission.
    private static void AddRuleSuggestions(
        List<PackItem> sink,
        CatalogEntry entry,
        HashSet<(string DocId, string Project, string Key)> metricHits)
    {
        foreach (CatalogSmell smell in entry.Smells)
        {
            if (smell is CatalogSmell.ByRule byRule)
            {
                AddRuleSuggestion(sink, entry, byRule.Rule, metricHits);
            }
        }
    }

    // The per-rule dispatch: skip SYA1201 and unknown rule IDs,
    // then iterate the metric hits for the rule's metric key.
    private static void AddRuleSuggestion(
        List<PackItem> sink,
        CatalogEntry entry,
        string rule,
        HashSet<(string DocId, string Project, string Key)> metricHits)
    {
        if (rule is "SYA1201")
        {
            return;
        }

        string? metricKey = MetricKeyForRule(rule);
        if (metricKey is null)
        {
            return;
        }

        foreach ((string docId, string project, string key) in metricHits)
        {
            if (string.Equals(key, metricKey, StringComparison.Ordinal))
            {
                string target = docId + " (" + project + ")";
                sink.Add(BuildItem(entry.Id, rule, target));
            }
        }
    }

    // One suggestion per advisory smell that matches the advisory
    // section's clone / candidate lists. The `<target>` is the
    // advisory item's name (`clone/...` or `reuse/...`), produced by
    // the shared helpers `AdvisorySectionBuilder.CloneName` and
    // `ReuseSectionBuilder.CandidateName`.
    private static void AddAdvisorySuggestions(
        List<PackItem> sink,
        CatalogEntry entry,
        IReadOnlyList<CloneRow> advisoryClones,
        IReadOnlyList<StructuralCandidate> structuralCandidates)
    {
        foreach (CatalogSmell smell in entry.Smells)
        {
            if (smell is CatalogSmell.ByAdvisory { Advisory: var advisory })
            {
                AddAdvisorySuggestion(sink, entry, advisory, advisoryClones, structuralCandidates);
            }
        }
    }

    // The per-smell dispatch: `type3-clone` iterates the clone list,
    // `structural-candidate` iterates the candidate list, anything
    // else is not an advisory the review pack can answer.
    private static void AddAdvisorySuggestion(
        List<PackItem> sink,
        CatalogEntry entry,
        string advisory,
        IReadOnlyList<CloneRow> advisoryClones,
        IReadOnlyList<StructuralCandidate> structuralCandidates)
    {
        if (advisory == Type3CloneSmell)
        {
            foreach (CloneRow clone in advisoryClones)
            {
                sink.Add(BuildItem(entry.Id, Type3CloneSmell, AdvisorySectionBuilder.CloneName(clone)));
            }
        }
        else if (advisory == StructuralCandidateSmell)
        {
            foreach (StructuralCandidate candidate in structuralCandidates)
            {
                sink.Add(BuildItem(entry.Id, StructuralCandidateSmell, ReuseSectionBuilder.CandidateName(candidate)));
            }
        }
    }

    private static PackItem BuildItem(string entryId, string smell, string target)
    {
        string name = "catalog/" + entryId + "/" + smell + "/" + target;
        string line = "- " + entryId + ": " + smell + " on " + target;
        return new PackItem(name, line);
    }

    // Plan Q1, Q2: closed mapping from rule ID to metric key. The
    // metric keys are the four `MetricEvaluator.Keys` values; the
    // rule IDs are the SYA01xx ones `MetricAnalyzer` emits. Local
    // because `ArchProfileMetrics.RuleIdForKey` covers only the three
    // report-only keys.
    private static string? MetricKeyForRule(string rule)
    {
        return rule switch
        {
            "SYA0101" => "cyclomatic_complexity",
            "SYA0102" => "maintainability_index",
            "SYA0103" => "class_coupling",
            "SYA0104" => "depth_of_inheritance",
            _ => null,
        };
    }
}