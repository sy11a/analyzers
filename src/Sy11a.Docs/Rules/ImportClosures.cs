using Sy11a.Docs.Repository;

namespace Sy11a.Docs.Rules;

// The closures of one run, each of them resolved once.
//
// The result of the closure of an entry file depends on the snapshot of
// the repository and on the entry file alone: it is the same result for
// every rule that reads it. One run therefore resolves every closure
// once, and every rule reads the result of the run.
//
// The rules of a run come one after the other, so the cache needs no
// lock: no two rules read the cache at the same time.
internal sealed class ImportClosures
{
    // The snapshot the closures are resolved against.
    private readonly RepositorySnapshot _snapshot;

    // The closures of the run, by the entry file they belong to.
    private readonly Dictionary<string, ImportClosureResult> _closures = [with(StringComparer.Ordinal)];

    public ImportClosures(RepositorySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        _snapshot = snapshot;
    }

    // The closure of the entry file: the result of the run when the
    // closure was resolved already, and the resolved closure otherwise.
    public async Task<ImportClosureResult> ForAsync(string entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (_closures.TryGetValue(entry, out ImportClosureResult? known))
        {
            return known;
        }

        ImportClosureResult closure = await ImportClosure
            .ResolveAsync(_snapshot, entry, ct)
            .ConfigureAwait(false);

        _closures[entry] = closure;
        return closure;
    }
}
