using Sy11a.Gate;

namespace Sy11a.Lint.SmallTests;

// #1438 part b: the network programs a restore plan stamps (BuildSandboxPlan.ForRestore). A plan never resolves them, so
// any fixed absolute paths pin the lists; a row that runs the plan in a real sandbox resolves the host's own instead
// (BuildSandboxProbe.TryResolveRestoreNetwork).
internal static class AnyRestoreNetwork
{
    public static RestoreNetworkPrograms Programs { get; } = new("/usr/bin/setpriv", "/usr/bin/unshare", "/usr/bin/pasta");
}
