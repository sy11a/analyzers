using Sy11a.Gate.GitProcess;

namespace Sy11a.Test.ProcessTests;

// The ownership seam of SandboxProgramTrust (#995 item 2): the read of a path's owner and mode — the one thing a test
// user cannot fake, because a root-owned file and a root-owned writable directory are not theirs to make. The seam is
// internal to Sy11a.Gate, and its InternalsVisibleTo names this project too: the preflight's own branch drives it — a
// bwrap the ownership check accepts and the probe cannot start as a sandbox — so the seam is reached directly, with the
// grant, and not through reflection.
// The seam is static and leaks into every test that runs after it: Set and Reset come in pairs, and the caller resets it
// in a finally.
internal static class OwnershipReadSeam
{
    // The seam answers every ownership read with the given answer; null means the path cannot be read.
    public static void Set(Func<string, (uint Uid, uint Mode)?> read) => SandboxProgramTrust.OwnershipRead = read;

    // The default again: the production path is the real libc read.
    public static void Reset() => SandboxProgramTrust.OwnershipRead = null;
}
