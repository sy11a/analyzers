namespace Sy11a.Gate;

// #1438 (b): the three programs that give a restore a network namespace
// of its own - util-linux's setpriv and unshare (the anchor that ties the
// whole chain to the gate's starting thread, BuildSandboxArguments.
// RestoreNetworkPrefix: setpriv's parent-death signal on unshare, and
// unshare's PID namespace whose init dies with it, taking pasta and the
// sandbox under it along) and passt's pasta (the namespace with a
// user-mode network stack: outbound TCP/UDP and DNS through its
// forwarder, no host listener reachable, no abstract unix socket of the
// host visible). All three are resolved ONCE, by the sandbox decision
// (BuildSandboxProbe.ResolveAvailableAsync), through SandboxProgramTrust
// exactly like bwrap (#951, #961), and probed under the restore's own
// shape before any repository code runs; the plans start exactly these
// paths (RestoreNetwork), never a fresh lookup.
public sealed record RestoreNetworkPrograms(
    string SetprivPath,
    string UnsharePath,
    string PastaPath);
