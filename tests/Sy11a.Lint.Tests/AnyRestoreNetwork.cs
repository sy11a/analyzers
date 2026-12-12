using Sy11a.Gate;

namespace Sy11a.Lint.Tests;

// #1438 part b: the network programs a restore plan stamps (BuildSandboxPlan.ForRestore). A plan never resolves them, so
// any fixed absolute paths pin the lists (Programs); a row that runs the plan in a real sandbox takes the host's own
// (RequireUsableAsync), resolved and probed the way the sandbox decision does, and skips where they are missing, untrusted or
// cannot give the restore a network namespace of its own.
internal static class AnyRestoreNetwork
{
    public static RestoreNetworkPrograms Programs { get; } = new("/usr/bin/setpriv", "/usr/bin/unshare", "/usr/bin/pasta");

    public static async Task<RestoreNetworkPrograms> RequireUsableAsync(string repositoryRoot, string bubblewrap, CancellationToken cancellationToken)
    {
        Assert.SkipUnless(
            BuildSandboxProbe.TryResolveRestoreNetwork(repositoryRoot, out RestoreNetworkPrograms? programs, out string? refusal),
            "setpriv, unshare or pasta is not on a trusted PATH entry of this host: " + refusal);
        Assert.SkipUnless(
            await BuildSandboxProbe.IsRestoreNetworkAvailableAsync(bubblewrap, programs, BuildSandboxProbe.ProbeTimeout, cancellationToken),
            "setpriv, unshare and pasta cannot give a sandbox a network namespace of its own on this host");
        return programs;
    }
}
