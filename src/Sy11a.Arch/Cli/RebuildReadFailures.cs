using System.Collections.Concurrent;

namespace Sy11a.Arch.Cli;

// The file reads of one rebuild that failed (#1369 S2b): Roslyn turns a
// text loader's exception into an empty document with no error the caller
// must look at, so the rebuild's loaders record every failure here and the
// rebuild refuses the load when any was recorded - a vanished document is
// never compiled as an empty one.
//
// The documents are parsed in parallel, so failures arrive in no fixed
// order; First is the failure of the ordinal-smallest path (#1369 review
// minor 4), so the same failed reads always give the same message.
internal sealed class RebuildReadFailures
{
    private readonly ConcurrentQueue<KeyValuePair<string, string>> _failures = new();

    public bool Any => !_failures.IsEmpty;

    public string First
    {
        get
        {
            return _failures.IsEmpty
                ? string.Empty
                : _failures.OrderBy(static failure => failure.Key, StringComparer.Ordinal).ThenBy(static failure => failure.Value, StringComparer.Ordinal).First().Value;
        }
    }

    public void Add(string path, string failure) => _failures.Enqueue(new KeyValuePair<string, string>(path, failure));
}
