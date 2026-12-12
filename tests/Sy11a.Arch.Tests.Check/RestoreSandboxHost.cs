using Sy11a.Gate;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The host condition of the rows that run a real restore in the build sandbox (#1369): Linux and a trusted bwrap that passes
/// the probe, with (#1438 part b) the trusted setpriv, unshare and pasta that give the restore a network namespace of its own; a host
/// without them skips the rows.
/// </summary>
internal static class RestoreSandboxHost
{
    public static async Task SkipUnlessSandboxAsync(string repository)
    {
        SkipUnlessLinux();
        BubblewrapDecision decision = await BuildSandboxProbe.ResolveAvailableAsync(repository, TestContext.Current.CancellationToken);
        Assert.SkipUnless(decision.TryGetPath(out _, out _), "no trusted, working bwrap, setpriv, unshare and pasta on this host");
    }

    public static void SkipUnlessLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the restore sandbox is Linux only (decision 0009)");
}
