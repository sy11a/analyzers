namespace Sy11a.Arch.Cli;

// The answer of one load of one or more targets (#1369 S2b; `debt A B`
// batches its targets into one load child): every target's Ok outcome in
// the order given, or the one failure of the batch (exit 2; no partial
// result, R-003).
internal sealed record LoadBatchOutcome(LoadOutcome.Failed? Failure, IReadOnlyList<LoadOutcome.Ok> Loaded)
{
    public static LoadBatchOutcome Of(LoadOutcome.Failed failure) => new(failure, []);
}
