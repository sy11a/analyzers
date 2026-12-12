using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The one sandbox decision of a load (#1369 S2b, RestoreRunner.DecideSandboxAsync):
// the resolved bwrap the restores and the load child run under, or null on a
// platform the build sandbox does not support (both steps run unsandboxed
// and say so on stderr, ruling Q1); Refusal is the SY-SANDBOX failure of a
// Linux host without a usable bwrap, decided before anything runs.
// Workspace is the profile workspace of a `--workspace` run, which the
// restore and the load sandboxes bind read-only and pin (#1447,
// ProfileWorkspaceBind); null outside profile mode, and named by every
// constructor call (no default). Network is the restore's own network
// programs (setpriv, unshare and pasta, #1438 part b), resolved and probed with the
// bwrap; null exactly when BubblewrapPath is, and a restore that finds a
// bwrap without them refuses (SY-SANDBOX, fail closed).
internal sealed record LoadSandboxDecision(string? BubblewrapPath, LoadOutcome.Failed? Refusal, string? Workspace, RestoreNetworkPrograms? Network);
