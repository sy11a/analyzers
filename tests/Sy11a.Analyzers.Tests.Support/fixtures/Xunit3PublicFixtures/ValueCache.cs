namespace Xunit3PublicFixtures;

public sealed class ValueCache<T>
{
    public IReadOnlyList<T> Items { get; } = [];
}
