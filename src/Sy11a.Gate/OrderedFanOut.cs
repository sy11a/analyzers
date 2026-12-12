namespace Sy11a.Gate;

// A bounded fan-out whose answers come back in the items' order: the
// signature verifies of the lint (#1368 C4a) and the remote head reads of the
// deps scan (#1047).
// At most `degree` items are worked on at once (never an unbounded Task per
// item); each answer lands in the slot of its own item, so the caller reads
// them in the order it handed the items over, whichever finished first. The
// work must not write state it shares with another item.
//
// Fail closed: an exception out of one item's work (or the caller's
// cancellation) cancels the token the other items run under and stops taking
// new items, and Parallel.ForEachAsync awaits every item still running before
// it rethrows - no work outlives the call, none is fire-and-forget.
public static class OrderedFanOut
{
    public static async Task<TResult[]> RunAsync<TItem, TResult>(
        IReadOnlyList<TItem> items,
        int degree,
        Func<TItem, CancellationToken, Task<TResult>> work,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentOutOfRangeException.ThrowIfLessThan(degree, 1);

        TResult[] results = new TResult[items.Count];
        ParallelOptions options = new()
        {
            MaxDegreeOfParallelism = degree,
            CancellationToken = ct,
        };
        await Parallel.ForEachAsync(
            Enumerable.Range(0, items.Count),
            options,
            async (index, token) => results[index] = await work(items[index], token).ConfigureAwait(false)).ConfigureAwait(false);
        return results;
    }
}
