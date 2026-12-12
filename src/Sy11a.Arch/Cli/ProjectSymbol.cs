namespace Sy11a.Arch.Cli;

// Key for the merge's per-(project, symbol) accumulator. The merge
// uses it to coalesce the manifest's entry for a symbol with every
// finding the evaluator emits for that symbol: same project, same
// documentation ID.
internal sealed record ProjectSymbol(string Project, string Symbol)
{
    public static IEqualityComparer<ProjectSymbol> KeyComparer { get; } = new KeyComparerImpl();

    private sealed class KeyComparerImpl : IEqualityComparer<ProjectSymbol>
    {
        public bool Equals(ProjectSymbol? x, ProjectSymbol? y)
            => x is not null && y is not null && x.Project == y.Project && x.Symbol == y.Symbol;

        public int GetHashCode(ProjectSymbol obj) => HashCode.Combine(obj.Project, obj.Symbol);
    }
}
