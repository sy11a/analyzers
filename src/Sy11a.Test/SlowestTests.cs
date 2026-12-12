namespace Sy11a.Test;

// Selects the slowest tests (R-087) for the report. Rows without a duration
// are dropped, then the survivors are sorted by duration descending, then by
// test name ordinal, then by project path ordinal, and the first `count` are
// returned. Ties break deterministically on name and path so the report is
// stable across runs of the same selection.
internal static class SlowestTests
{
    public static IReadOnlyList<TimedTest> Select(IEnumerable<TimedTest> tests, int count)
    {
        ArgumentNullException.ThrowIfNull(tests);
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        return
        [
            .. tests
                .Where(t => t.Duration is not null)
                .OrderByDescending(t => t.Duration.GetValueOrDefault())
                .ThenBy(t => t.TestName, StringComparer.Ordinal)
                .ThenBy(t => t.ProjectPath, StringComparer.Ordinal)
                .Take(count),
        ];
    }
}
