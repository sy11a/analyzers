namespace Sy11a.Arch.Cli;

// The shared top-N cut of the sorted metric reports: the coupling
// pairs (`ChangeCouplingCalculator`) and the LCOM4 types
// (`Lcom4Calculator`) both keep the first `maxReported` items of a
// sorted list and report how many were trimmed, so the report's
// footer can say "N more" (the same CutOff/Trimmed shape
// `MarkdownTable`'s `extraTrimmed` consumes).
internal static class TopCut
{
    public static (List<T> Shown, int Trimmed) Apply<T>(List<T> sorted, int maxReported)
    {
        int shown = Math.Min(sorted.Count, maxReported);
        List<T> cut = sorted.Count > shown
            ? sorted.GetRange(0, shown)
            : [.. sorted];
        return (cut, Math.Max(0, sorted.Count - shown));
    }
}
