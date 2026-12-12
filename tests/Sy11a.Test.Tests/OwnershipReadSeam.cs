using Sy11a.Gate.GitProcess;

namespace Sy11a.Test.Tests;

// The ownership seam of SandboxProgramTrust (#995 item 2) for the rows of this project that run the host's real git
// (#1042: git is judged by the same check as docker): the read of a path's owner and mode, answered as a root-owned,
// unwritable chain. Sy11a.Gate grants InternalsVisibleTo to this project, so the seam is reached directly. The seam is
// static and leaks into every test that runs after it: SetRootOwned and Reset come in pairs, and the class that sets it
// resets it in its dispose.
internal static class OwnershipReadSeam
{
    // The seam answers every ownership read as a root-owned, unwritable path: the shape a test user cannot create.
    public static void SetRootOwned() => SandboxProgramTrust.OwnershipRead = static _ => (Uid: 0u, Mode: 0u);

    // The default again: the production path is the real libc read.
    public static void Reset() => SandboxProgramTrust.OwnershipRead = null;
}
