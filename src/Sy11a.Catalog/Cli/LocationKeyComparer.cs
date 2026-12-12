namespace Sy11a.Catalog.Cli;

internal sealed class LocationKeyComparer : IEqualityComparer<LocationKey>
{
    public static readonly LocationKeyComparer Instance = new();

    public bool Equals(LocationKey? x, LocationKey? y)
    {
        if (x is null)
        {
            return y is null;
        }

        if (y is null)
        {
            return false;
        }

        return x.RuleId == y.RuleId
            && x.Path == y.Path
            && x.Line == y.Line
            && x.Column == y.Column;
    }

    public int GetHashCode(LocationKey obj) => HashCode.Combine(obj.RuleId, obj.Path, obj.Line, obj.Column);
}