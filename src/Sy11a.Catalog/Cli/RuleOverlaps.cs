namespace Sy11a.Catalog.Cli;

internal static class RuleOverlaps
{
    public static IReadOnlyList<OverlapEntry> ComputeOverlaps(IEnumerable<RuleState> rules)
    {
        List<RuleState> rulesList = [.. rules];
        Dictionary<string, RuleState> ruleById = rulesList.ToDictionary(static r => r.Id, StringComparer.Ordinal);
        Dictionary<string, List<(string RuleId, string Package)>> lineKeyToRules = BuildLineKeyMap(rulesList);

        List<OverlapEntry> overlaps = BuildOverlapEntries(lineKeyToRules, ruleById);
        overlaps.Sort(static (x, y) =>
        {
            int c = y.Shared.CompareTo(x.Shared);
            if (c is not 0)
            {
                return c;
            }

            c = StringComparer.Ordinal.Compare(x.A, y.A);
            if (c is not 0)
            {
                return c;
            }

            return StringComparer.Ordinal.Compare(x.B, y.B);
        });
        return overlaps;
    }

    private static Dictionary<string, List<(string RuleId, string Package)>> BuildLineKeyMap(List<RuleState> rules)
    {
        Dictionary<string, List<(string RuleId, string Package)>> lineKeyToRules = [with(StringComparer.Ordinal)];
        foreach (RuleState rule in rules)
        {
            foreach (string key in rule.LineKeys)
            {
                AppendLineKey(lineKeyToRules, key, rule.Id, rule.Package);
            }
        }
        return lineKeyToRules;
    }

    private static void AppendLineKey(
        Dictionary<string, List<(string RuleId, string Package)>> lineKeyToRules,
        string key,
        string ruleId,
        string package)
    {
        if (!lineKeyToRules.TryGetValue(key, out List<(string RuleId, string Package)>? list))
        {
            List<(string RuleId, string Package)> newList = [];
            lineKeyToRules[key] = newList;
            list = newList;
        }
        list.Add((ruleId, package));
    }

    private static List<OverlapEntry> BuildOverlapEntries(
        Dictionary<string, List<(string RuleId, string Package)>> lineKeyToRules,
        Dictionary<string, RuleState> ruleById)
    {
        Dictionary<(string a, string ap, string b, string bp), int> shared = [];
        foreach ((string _, List<(string RuleId, string Package)>? rulesAtKey) in lineKeyToRules)
        {
            if (rulesAtKey.Count < 2)
            {
                continue;
            }
            AccumulateSharedPairs(rulesAtKey, shared);
        }

        List<OverlapEntry> overlaps = [];
        foreach (((string a, string ap, string b, string bp) k, int count) in shared)
        {
            if (!IsSignificantOverlap(k, count, ruleById))
            {
                continue;
            }
            overlaps.Add(new OverlapEntry(k.a, k.ap, k.b, k.bp, count, ruleById[k.a].LineKeys.Count, ruleById[k.b].LineKeys.Count));
        }
        return overlaps;
    }

    private static void AccumulateSharedPairs(
        List<(string RuleId, string Package)> rulesAtKey,
        Dictionary<(string a, string ap, string b, string bp), int> shared)
    {
        List<(string RuleId, string Package)> sorted = [.. rulesAtKey
            .OrderBy(x => x.RuleId, StringComparer.Ordinal)
            .ThenBy(x => x.Package, StringComparer.Ordinal),];
        for (int i = 0; i < sorted.Count; i++)
        {
            for (int j = i + 1; j < sorted.Count; j++)
            {
                (string iRuleId, string iPackage) = sorted[i];
                (string jRuleId, string jPackage) = sorted[j];
                if (string.Equals(iPackage, jPackage, StringComparison.Ordinal))
                {
                    continue;
                }
                (string, string, string, string) key = (iRuleId, iPackage, jRuleId, jPackage);
                _ = shared.TryGetValue(key, out int n);
                shared[key] = n + 1;
            }
        }
    }

    private static bool IsSignificantOverlap(
        (string a, string ap, string b, string bp) k,
        int count,
        Dictionary<string, RuleState> ruleById)
    {
        int aLines = ruleById[k.a].LineKeys.Count;
        int bLines = ruleById[k.b].LineKeys.Count;
        return count >= 3 || count * 2 >= Math.Min(aLines, bLines);
    }
}