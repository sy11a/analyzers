namespace Sy11a.Test;

// The test pyramid (R-085), in percent of the run's tests, per declared tier.
// Always exposes the three tiers in fixed order, even when a tier has no
// tests: a tier with zero tests still prints as zero with a null share. The
// targets come from TestPolicy (operator decision 4 of 2026-10-12). Every
// input row counts once, whatever its outcome; a theory row is one row.
internal sealed class TestPyramid
{
    public TestPyramidTier Small { get; }
    public TestPyramidTier Medium { get; }
    public TestPyramidTier Large { get; }

    private TestPyramid(TestPyramidTier small, TestPyramidTier medium, TestPyramidTier large)
    {
        Small = small;
        Medium = medium;
        Large = large;
    }

    // Counts the input rows per tier and folds each into a tier with its share
    // of the total. The share is null when the total is 0 (no tests ran); the
    // renderer then prints "-". Any tier other than exactly "small", "medium"
    // or "large" is not counted, and the project selector already rejects such
    // tiers, so the input never carries one.
    public static TestPyramid Compute(IEnumerable<string> tierPerTestResult)
    {
        ArgumentNullException.ThrowIfNull(tierPerTestResult);

        int small = 0;
        int medium = 0;
        int large = 0;
        foreach (string tier in tierPerTestResult)
        {
            if (string.Equals(tier, "small", StringComparison.Ordinal))
            {
                small++;
            }
            else if (string.Equals(tier, "medium", StringComparison.Ordinal))
            {
                medium++;
            }
            else if (string.Equals(tier, "large", StringComparison.Ordinal))
            {
                large++;
            }
        }

        int total = small + medium + large;
        return new TestPyramid(
            new TestPyramidTier("small", small, total is 0 ? null : small * 100.0 / total, TestPolicy.PyramidTargetSmall),
            new TestPyramidTier("medium", medium, total is 0 ? null : medium * 100.0 / total, TestPolicy.PyramidTargetMedium),
            new TestPyramidTier("large", large, total is 0 ? null : large * 100.0 / total, TestPolicy.PyramidTargetLarge));
    }
}
