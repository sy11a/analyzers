using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The ownership seam of <see cref="SandboxProgramTrust"/> for the rows that start a fake git planted in a user-owned
/// directory (#1042): git passes the ownership check docker, tar and bwrap pass, and the owner of a path is the one thing
/// a test user cannot fake, so those rows answer every ownership read as a root-owned, unwritable chain. The seam is
/// static and leaks into every test that runs after it: <see cref="Set"/> and <see cref="Reset"/> come in pairs, and the
/// class that sets it resets it in its dispose.
/// </summary>
internal static class RootOwnedSeam
{
    public static void Set() => SandboxProgramTrust.OwnershipRead = static _ => (Uid: 0u, Mode: 0u);

    public static void Reset() => SandboxProgramTrust.OwnershipRead = null;
}
