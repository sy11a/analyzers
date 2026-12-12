namespace Sy11a.Test.Mutation;

// The selection of mutation-testing survivors `mutate --affected` reports
// (case 0002 M4, T43, R-091). Pure: takes the runs the recorder produced,
// the complexity lookup the caller built, and a cap, and returns the list
// without touching the file system, the environment or any process.
//
// Determinism. The same input in any run order produces the same rows and
// counts. `CoveringTests` is sorted with `StringComparer.Ordinal`, so row
// order does not depend on the order the runs were recorded; the only row
// field that depends on input order is `OriginalText`, which the spec takes
// from the first run.
internal static class SurvivorSelector
{
    private const string StatusKilled = "Killed";
    private const string StatusTimeout = "Timeout";
    private const string StatusSurvived = "Survived";
    private const string StatusNoCoverage = "NoCoverage";

    public static SurvivorSelection Select(
        IReadOnlyList<MutationRunResult> runs,
        Func<string, int, int> complexityAt,
        int cap)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(complexityAt);
        if (cap < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cap), cap, "cap must be at least 0");
        }

        Dictionary<MutantKey, MergedMutant> merged = MergeRuns(runs);
        (List<SelectedSurvivor> survivors, int survivedMutants, int noFastTest) =
            CollectSurvivors(merged, complexityAt);
        List<SelectedSurvivor> ranked = RankOnePerLine(survivors);
        int survivedLines = ranked.Count;
        int droppedByCap = Math.Max(0, survivedLines - cap);
        if (ranked.Count > cap)
        {
            ranked.RemoveRange(cap, ranked.Count - cap);
        }

        return new SurvivorSelection(ranked, survivedMutants, survivedLines, droppedByCap, noFastTest);
    }

    // Walk the recorded runs once. Each unique mutant (keyed on its source
    // location, mutator name and replacement string) is folded into one
    // MergedMutant: the first run wins the `OriginalText`, the surviving
    // runs contribute the covering tests, and the verdict accumulates per
    // the spec's precedence (Killed/Timeout > Survived > NoCoverage).
    // Ignored statuses (CompileError, RuntimeError, Ignored, Pending,
    // anything else) take no part in the merge: they neither kill the mutant,
    // let it survive, nor count toward the uncovered bucket.
    private static Dictionary<MutantKey, MergedMutant> MergeRuns(IReadOnlyList<MutationRunResult> runs)
    {
        Dictionary<MutantKey, MergedMutant> merged = [];
        foreach (MutationRunResult run in runs)
        {
            foreach (MutantResult mutant in run.Mutants)
            {
                MutantKey key = new(
                    mutant.File,
                    mutant.StartLine,
                    mutant.StartColumn,
                    mutant.EndLine,
                    mutant.EndColumn,
                    mutant.Mutator,
                    mutant.Replacement);
                if (!merged.TryGetValue(key, out MergedMutant? entry))
                {
                    entry = new MergedMutant(mutant.OriginalText);
                    merged.Add(key, entry);
                }

                entry.Apply(mutant.Status, mutant.CoveringTests);
            }
        }

        return merged;
    }

    // Materialise the merged view into SelectedSurvivor rows: survivors get
    // their `MethodComplexity` filled in, detected mutants are skipped, and
    // the rest are counted into `noFastTest` (R-091, "no fast test
    // reaches it"). The order of the list still depends on the iteration
    // order of `merged`; the rank step below is total, so the final order
    // is deterministic regardless of how the dictionary surfaces entries.
    private static (List<SelectedSurvivor> Survivors, int SurvivedMutants, int NoFastTest) CollectSurvivors(
        Dictionary<MutantKey, MergedMutant> merged,
        Func<string, int, int> complexityAt)
    {
        List<SelectedSurvivor> survivors = [];
        int survivedMutants = 0;
        int noFastTest = 0;
        foreach (KeyValuePair<MutantKey, MergedMutant> entry in merged)
        {
            MergedMutant mutant = entry.Value;
            if (mutant.IsDetected)
            {
                continue;
            }

            if (mutant.IsSurvived)
            {
                survivedMutants++;
                survivors.Add(BuildSelectedSurvivor(entry.Key, mutant, complexityAt));
                continue;
            }

            if (mutant.IsUncovered)
            {
                noFastTest++;
            }
        }

        return (survivors, survivedMutants, noFastTest);
    }

    private static List<SelectedSurvivor> RankOnePerLine(List<SelectedSurvivor> survivors)
    {
        Dictionary<(string File, int StartLine), SelectedSurvivor> byLine = [];
        foreach (SelectedSurvivor survivor in survivors)
        {
            (string File, int StartLine) key = (survivor.File, survivor.StartLine);
            if (!byLine.TryGetValue(key, out SelectedSurvivor? existing)
                || CompareSurvivor(survivor, existing) < 0)
            {
                byLine[key] = survivor;
            }
        }

        List<SelectedSurvivor> ranked = [.. byLine.Values];
        ranked.Sort(static (a, b) =>
        {
            int byComplexity = b.MethodComplexity.CompareTo(a.MethodComplexity);
            if (byComplexity is not 0)
            {
                return byComplexity;
            }

            int byFile = string.CompareOrdinal(a.File, b.File);
            if (byFile is not 0)
            {
                return byFile;
            }

            return a.StartLine.CompareTo(b.StartLine);
        });
        return ranked;
    }

    private static int CompareSurvivor(SelectedSurvivor left, SelectedSurvivor right)
    {
        int mutator = string.CompareOrdinal(left.Mutator, right.Mutator);
        if (mutator is not 0)
        {
            return mutator;
        }

        int startColumn = left.StartColumn.CompareTo(right.StartColumn);
        if (startColumn is not 0)
        {
            return startColumn;
        }

        int endLine = left.EndLine.CompareTo(right.EndLine);
        if (endLine is not 0)
        {
            return endLine;
        }

        int endColumn = left.EndColumn.CompareTo(right.EndColumn);
        if (endColumn is not 0)
        {
            return endColumn;
        }

        return string.CompareOrdinal(left.Replacement, right.Replacement);
    }

    private static SelectedSurvivor BuildSelectedSurvivor(
        MutantKey key,
        MergedMutant mutant,
        Func<string, int, int> complexityAt)
    {
        int methodComplexity = complexityAt(key.File, key.StartLine);
        return new SelectedSurvivor(
            key.File,
            key.StartLine,
            key.StartColumn,
            key.EndLine,
            key.EndColumn,
            key.Mutator,
            mutant.OriginalText,
            key.Replacement,
            mutant.UniqueCoveringTests,
            methodComplexity);
    }

    // The seven-field identity the spec picks for a mutant across runs,
    // compared ordinally by `Dictionary<MutantKey, ...>`.
    private sealed record MutantKey(
        string File,
        int StartLine,
        int StartColumn,
        int EndLine,
        int EndColumn,
        string Mutator,
        string Replacement);

    // The accumulated view of one merged mutant: the first run's original
    // text the spec asks for, the cross-run verdict, and the ordinal distinct
    // union of the covering tests from the runs that called it `Survived`.
    // `UniqueCoveringTests` materialises a copy sorted with
    // `StringComparer.Ordinal` on each access, so row order is deterministic
    // regardless of the order the runs were recorded. The list is `[]` when
    // every Survived run listed no covering tests; covering tests from
    // non-Survived runs are ignored.
    private sealed class MergedMutant
    {
        private readonly HashSet<string> _coveringTests = [with(StringComparer.Ordinal)];

        public MergedMutant(string originalText) => OriginalText = originalText;

        public string OriginalText { get; }

        public IReadOnlyList<string> UniqueCoveringTests =>
            [.. _coveringTests.Order(StringComparer.Ordinal)];

        public bool IsDetected { get; private set; }

        public bool IsSurvived { get; private set; }

        public bool HasNoCoverage { get; private set; }

        // "Uncovered" iff at least one run that named this mutant reported
        // NoCoverage and the verdict is neither detected nor survived. Any
        // Killed, Timeout or Survived disqualifies the bucket; ignored
        // statuses are not counted at all, so a mutant that is NoCoverage
        // in one run and CompileError (or any other ignored status) in
        // another is still uncovered.
        public bool IsUncovered => HasNoCoverage && !IsDetected && !IsSurvived;

        public void Apply(string status, IReadOnlyList<string> coveringTests)
        {
            switch (status)
            {
                case StatusKilled:
                case StatusTimeout:
                    {
                        IsDetected = true;
                        break;
                    }

                case StatusSurvived:
                    {
                        IsSurvived = true;
                        foreach (string test in coveringTests)
                        {
                            _coveringTests.Add(test);
                        }

                        break;
                    }

                case StatusNoCoverage:
                    {
                        HasNoCoverage = true;
                        break;
                    }
            }
        }
    }
}
