namespace Sy11a.Gate;

// The one sandbox decision of a tool's run (#1369 S2b; moved here from the
// arch's RestoreRunner.DecideSandboxAsync in #1369 S4-1a, so that
// sy11a-arch and sy11a-test decide with one code path): the resolved bwrap
// the tool's restore and the steps after it run under, and the restore's
// own network programs (#1438 part b), both null on a platform the build
// sandbox does not support (the steps run unsandboxed and say so). Refusal
// is the raw text of a Linux host without a usable bwrap, decided before
// anything runs; each tool maps it to its own id (SY-SANDBOX for the arch,
// SYT-PREFLIGHT for sy11a-test). Public, because no InternalsVisibleTo
// grant of the gate reaches Sy11a.Arch or Sy11a.Test.
public sealed record ToolSandboxDecision(string? BubblewrapPath, RestoreNetworkPrograms? Network, string? Refusal)
{
    public static async Task<ToolSandboxDecision> DecideAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        if (!BuildSandboxProbe.IsSupportedPlatform)
        {
            return new ToolSandboxDecision(BubblewrapPath: null, Network: null, Refusal: null);
        }

        BubblewrapDecision decision = await BuildSandboxProbe.ResolveAvailableAsync(repositoryRoot, cancellationToken).ConfigureAwait(false);
        return decision.TryGetPath(out string? bubblewrapPath, out string? refusal)
            ? new ToolSandboxDecision(bubblewrapPath, decision.Network, Refusal: null)
            : new ToolSandboxDecision(BubblewrapPath: null, Network: null, refusal);
    }
}
