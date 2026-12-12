using System.Diagnostics.CodeAnalysis;

namespace Sy11a.Gate;

// The answer of BuildSandboxProbe.ResolveAvailableAsync (#1369): the
// resolved, probed bwrap full path, or the refusal text (SY-SANDBOX). The
// two factories set exactly one of the two, and TryGetPath hands the caller
// the one that is set. Since #1438 part b an available decision carries the
// restore's network programs too (setpriv, unshare and pasta, resolved and probed
// with bwrap): a restore plan starts exactly those paths. A decision made
// without them (the one-argument factory) gives a restore none, and the
// restore plans refuse it (fail closed).
public sealed class BubblewrapDecision
{
    private readonly string? _path;
    private readonly string _refusal;

    private BubblewrapDecision(string? path, string refusal, RestoreNetworkPrograms? network)
    {
        _path = path;
        _refusal = refusal;
        Network = network;
    }

    // The restore's network programs; null on a refused decision and on
    // one made by the one-argument factory.
    public RestoreNetworkPrograms? Network { get; }

    public static BubblewrapDecision Available(string path) => new(path, string.Empty, network: null);

    public static BubblewrapDecision Available(string path, RestoreNetworkPrograms network)
    {
        ArgumentNullException.ThrowIfNull(network);
        return new(path, string.Empty, network);
    }

    public static BubblewrapDecision Refused(string refusal) => new(path: null, refusal, network: null);

    public bool TryGetPath([NotNullWhen(true)] out string? path, [NotNullWhen(false)] out string? refusal)
    {
        if (_path is { } found)
        {
            path = found;
            refusal = null;
            return true;
        }

        path = null;
        refusal = _refusal;
        return false;
    }
}
