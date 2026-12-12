namespace Sy11aTemplateNamespace;

public sealed class Sy11aAggregateName : IAggregateRoot
{
    public string Name { get; }
    private readonly List<Sy11aAggregateNameItem> _items = [];
    public IReadOnlyList<Sy11aAggregateNameItem> Items => _items;

    private Sy11aAggregateName(string name) => Name = name;

    public static Sy11aAggregateName Create(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return new Sy11aAggregateName(name);
    }

    public void AddItem(Sy11aAggregateNameItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _items.Add(item);
    }
}
