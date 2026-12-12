using Sy11a.Gate.GitProcess;

namespace Sy11a.Deps.Tests;

// The ownership seam of SandboxProgramTrust (#995 item 2) for the rows of this project that start a fake or counting git in
// this process: the fake is a user-owned script, which the ownership check of git (#1042) refuses, and the owner of a path
// is the one thing a test user cannot fake - so those rows answer the read as a root-owned, unwritable chain through the
// seam. The seam is static and leaks into every test that runs after it: SetRootOwned and Reset come in pairs, and the row
// resets it in a finally. A child process cannot carry the seam: the rows that run the built tool keep a real ownership
// read.
internal static class OwnershipReadSeam
{
    // Every ownership read answers root-owned with no write bit.
    public static void SetRootOwned() => SandboxProgramTrust.OwnershipRead = static _ => (Uid: 0u, Mode: 0u);

    // The default again: the production path is the real libc read.
    public static void Reset() => SandboxProgramTrust.OwnershipRead = null;
}
