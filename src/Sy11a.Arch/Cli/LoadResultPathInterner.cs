namespace Sy11a.Arch.Cli;

// The path table the writer builds (#1369 S2b): each distinct path once, in
// first-use order, so a project's ~170 ref-pack references cost an index
// each instead of a path each.
internal sealed class LoadResultPathInterner
{
    private readonly Dictionary<string, int> _indices = [with(StringComparer.Ordinal)];
    private readonly List<string> _paths = [];

    public IReadOnlyList<string> Paths => _paths;

    public int Add(string path)
    {
        if (_indices.TryGetValue(path, out int index))
        {
            return index;
        }

        index = _paths.Count;
        _paths.Add(path);
        _indices[path] = index;
        return index;
    }
}
