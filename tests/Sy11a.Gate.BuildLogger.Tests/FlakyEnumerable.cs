using System.Collections;

namespace Sy11a.Gate.BuildLogger.Tests;

// An enumerable whose first `failures` enumerations throw (a live collection modified under the
// reader); later ones yield `inner`. Enumerations counts every attempt.
internal sealed class FlakyEnumerable : IEnumerable
{
    private readonly IEnumerable _inner;
    private readonly Func<Exception> _failure;
    private readonly int _failures;

    public FlakyEnumerable(IEnumerable inner, Func<Exception> failure, int failures)
    {
        _inner = inner;
        _failure = failure;
        _failures = failures;
    }

    public int Enumerations { get; private set; }

    public IEnumerator GetEnumerator()
    {
        Enumerations++;
        if (Enumerations <= _failures)
        {
            throw _failure();
        }

        return _inner.GetEnumerator();
    }
}
