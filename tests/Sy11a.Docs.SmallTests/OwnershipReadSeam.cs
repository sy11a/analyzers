using Sy11a.Gate.GitProcess;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The ownership seam of <see cref="SandboxProgramTrust"/> for the fixture that runs the host's real git (#1042): git
/// passes the ownership check docker, tar and bwrap pass, and inside the test sandbox a root-owned path reads as the
/// nobody user, so the fixture answers every ownership read as a root-owned, unwritable chain. The seam is static and
/// leaks into every test that runs after it: <see cref="SetRootOwned"/> and <see cref="Reset"/> come in pairs, and the
/// fixture resets it in its dispose. No other class of this project reads an ownership, so a fixture's lifetime is the
/// only window it is set in.
/// </summary>
internal static class OwnershipReadSeam
{
    public static void SetRootOwned() => SandboxProgramTrust.OwnershipRead = static _ => (Uid: 0u, Mode: 0u);

    public static void Reset() => SandboxProgramTrust.OwnershipRead = null;
}
