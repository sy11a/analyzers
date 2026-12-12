using System.Runtime.InteropServices;
using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Test.Mutation;

// Groups the mutants from every run by the manifest module they belong
// to (case 0002 M4, R-093). Pure: takes the runs, the manifest's
// modules and a (file, line) -> namespace lookup; one score per module,
// ordered by module name ordinal.
internal static class ModuleGrouping
{
    public static IReadOnlyList<MutationModuleScore> GroupByModule(
        IReadOnlyList<MutationRunResult> runs,
        IReadOnlyList<ManifestModule> modules,
        Func<string, int, string?> namespaceAt)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(namespaceAt);

        if (modules.Count is 0)
        {
            return [];
        }

        Dictionary<string, ModuleAggregate> aggregates = AllocateAggregates(modules);

        foreach (MutationRunResult run in runs)
        {
            foreach (MutantResult mutant in run.Mutants)
            {
                Accumulate(aggregates, modules, namespaceAt, mutant);
            }
        }

        return BuildScores(aggregates);
    }

    private static Dictionary<string, ModuleAggregate> AllocateAggregates(IReadOnlyList<ManifestModule> modules)
    {
        Dictionary<string, ModuleAggregate> aggregates = [with(StringComparer.Ordinal)];
        foreach (ManifestModule module in modules)
        {
            aggregates[module.Name] = new ModuleAggregate();
        }

        return aggregates;
    }

    private static void Accumulate(
        Dictionary<string, ModuleAggregate> aggregates,
        IReadOnlyList<ManifestModule> modules,
        Func<string, int, string?> namespaceAt,
        MutantResult mutant)
    {
        string? ns = namespaceAt(mutant.File, mutant.StartLine);
        if (ns is null)
        {
            return;
        }

        ManifestModule? matched = MostSpecificMatch(ns, modules);
        if (matched is null)
        {
            return;
        }

        ModuleAggregate aggregate = aggregates[matched.Name];
        switch (mutant.Status)
        {
            case MutantStatus.Killed:
                {
                    aggregate.Killed++;
                    break;
                }

            case MutantStatus.Survived:
                {
                    aggregate.Survived++;
                    break;
                }

            case MutantStatus.NoCoverage:
                {
                    aggregate.NoCoverage++;
                    break;
                }

            case MutantStatus.Timeout:
                {
                    aggregate.Timeout++;
                    break;
                }
        }
    }

    private static IReadOnlyList<MutationModuleScore> BuildScores(Dictionary<string, ModuleAggregate> aggregates)
    {
        List<MutationModuleScore> scores = [];
        foreach (KeyValuePair<string, ModuleAggregate> entry in aggregates)
        {
            ModuleAggregate aggregate = entry.Value;
            int mutants = aggregate.Killed + aggregate.Timeout + aggregate.Survived + aggregate.NoCoverage;
            if (mutants is 0)
            {
                continue;
            }

            scores.Add(new MutationModuleScore(
                Module: entry.Key,
                Score: MutationRunCounts.Score(aggregate.Killed, aggregate.Timeout, aggregate.Survived, aggregate.NoCoverage),
                Mutants: mutants));
        }

        scores.Sort(static (a, b) => string.CompareOrdinal(a.Module, b.Module));
        return scores;
    }

    // The most specific module whose pattern matches `namespace`:
    // more literal segments, then more segments, then first declared.
    private static ManifestModule? MostSpecificMatch(string ns, IReadOnlyList<ManifestModule> modules)
    {
        ManifestModule? best = null;
        int bestLiterals = -1;
        int bestSegments = -1;
        int bestOrder = int.MaxValue;
        for (int index = 0; index < modules.Count; index++)
        {
            ManifestModule module = modules[index];
            PatternSpec bestForModule = BestMatch(ns, module);
            if (bestForModule.Literals < 0)
            {
                continue;
            }

            if (bestForModule.Literals > bestLiterals
                || (bestForModule.Literals == bestLiterals && bestForModule.Segments > bestSegments)
                || (bestForModule.Literals == bestLiterals && bestForModule.Segments == bestSegments && index < bestOrder))
            {
                best = module;
                bestLiterals = bestForModule.Literals;
                bestSegments = bestForModule.Segments;
                bestOrder = index;
            }
        }

        return best;
    }

    private static PatternSpec BestMatch(string ns, ManifestModule module)
    {
        int literals = -1;
        int segments = -1;
        foreach (NamespacePattern pattern in module.Patterns)
        {
            if (!pattern.Matches(ns))
            {
                continue;
            }

            int patternLiterals = CountLiterals(pattern);
            int patternSegments = CountSegments(pattern);
            if (literals < 0
                || patternLiterals > literals
                || (patternLiterals == literals && patternSegments > segments))
            {
                literals = patternLiterals;
                segments = patternSegments;
            }
        }

        return new PatternSpec(literals, segments);
    }

    private static int CountLiterals(NamespacePattern pattern)
    {
        int count = 0;
        foreach (string segment in pattern.Pattern.Split('.'))
        {
            if (segment is not "*")
            {
                count++;
            }
        }

        return count;
    }

    private static int CountSegments(NamespacePattern pattern) =>
        pattern.Pattern.Split('.').Length;

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PatternSpec(int Literals, int Segments);

    private sealed class ModuleAggregate
    {
        public int Killed;
        public int Survived;
        public int NoCoverage;
        public int Timeout;
    }
}
