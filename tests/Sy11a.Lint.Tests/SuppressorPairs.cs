namespace Sy11a.Lint.Tests;

/// <summary>
/// Every allowlisted (suppressor, rule) pair. SuppressionFindingTests (small tier) runs them against the report and
/// SuppressorTrustTests (large tier) against the healthy analyzer record, so the list is linked into both projects.
/// </summary>
internal static class SuppressorPairs
{
    public static TheoryData<string, string> Allowlisted()
    {
        return new()
        {
            { "SYS0001", "CA1515" },
            { "SYS0002", "MA0182" },
            { "SYS0003", "CA5391" },
            { "SYS0004", "CA1862" },
            { "SYS0005", "VSTHRD202" },
            { "SYS0006", "MA0053" },
            { "SYS0006", "CA1852" },
            { "xUnitSuppress-CA1515", "CA1515" },
            { "MAS0001", "CA1822" },
            { "MAS0002", "CA1822" },
            { "MAS0003", "IDE0058" },
            { "MAS0004", "CA1507" },
        };
    }
}
