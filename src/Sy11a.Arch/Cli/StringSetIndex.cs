namespace Sy11a.Arch.Cli;

// A dictionary from a key to a set of strings, filled one value at a time:
// the get-or-create-then-add step both ChangeCouplingCalculator (commits per
// entity) and InitDrafter (cycle targets per source layer) need, written once.
internal static class StringSetIndex
{
    public static void Add<TSet>(Dictionary<string, TSet> index, string key, string value, Func<TSet> create)
        where TSet : ISet<string>
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(create);

        if (!index.TryGetValue(key, out TSet? set))
        {
            set = create();
            index[key] = set;
        }

        _ = set.Add(value);
    }
}
