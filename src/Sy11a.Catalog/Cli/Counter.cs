namespace Sy11a.Catalog.Cli;

internal sealed class Counter
{
    private readonly Dictionary<string, int> _counts = [with(StringComparer.Ordinal)];

    public int Total => _counts.Values.Sum();

    public void Increment(string repo) => _counts[repo] = _counts.TryGetValue(repo, out int v) ? v + 1 : 1;

    public Dictionary<string, int> Snapshot() => new(_counts, StringComparer.Ordinal);
}