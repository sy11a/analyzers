namespace Sy11a.Catalog.Cli;

internal sealed class AnalyzerFailureEntryComparer : IEqualityComparer<AnalyzerFailureEntry>
{
    public static readonly AnalyzerFailureEntryComparer Instance = new();

    public bool Equals(AnalyzerFailureEntry? x, AnalyzerFailureEntry? y)
    {
        if (x is null)
        {
            return y is null;
        }

        if (y is null)
        {
            return false;
        }

        return x.Repository == y.Repository && x.Message == y.Message;
    }

    public int GetHashCode(AnalyzerFailureEntry obj) => HashCode.Combine(obj.Repository, obj.Message);
}