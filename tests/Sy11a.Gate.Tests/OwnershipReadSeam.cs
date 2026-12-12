using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The ownership seam of <see cref="SandboxProgramTrust"/> for the rows that run the host's real git (#1042): git passes
/// the ownership check docker, tar and bwrap pass, and inside the test sandbox a root-owned path reads as the nobody user,
/// so those rows answer every ownership read as a root-owned, unwritable chain. The seam is static and leaks into every
/// test that runs after it: <see cref="SetRootOwned"/> and <see cref="Reset"/> come in pairs, and the class that sets it
/// resets it in its dispose.
/// </summary>
internal static class OwnershipReadSeam
{
    public static void SetRootOwned() => SandboxProgramTrust.OwnershipRead = static _ => (Uid: 0u, Mode: 0u);

    public static void Reset() => SandboxProgramTrust.OwnershipRead = null;
}
