using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The stat seams of the gate's ownership checks for a small row: the stat answer of every path, so the chain is judged on
/// the shape a row hands over and not on the host's directories, and the create, resolve and delete of the private root.
/// Dispose puts every seam back to null.
/// </summary>
internal sealed class GateSeamScope : IDisposable
{
    public const string CollectionName = "sy11a-gate-seams";

    // Mode bits as the libc stat returns them (permission bits and the sticky bit).
    public const uint Mode0700 = 0x1C0;
    public const uint Mode0777 = 0x1FF;
    public const uint Mode0775 = 0x1FD;

    // A gid no group of this host is the user's private group for.
    public const uint ForeignGid = 61000;

    public static uint Me => UnixIdentity.EffectiveUserId();

    /// <summary>
    /// A uid that is neither the user's nor root's.
    /// </summary>
    public static uint Stranger => Me is 4242u ? 4243u : 4242u;

    /// <summary>
    /// Every path answers as the user's own directory with this mode.
    /// </summary>
    public static void AllPathsAre(uint mode)
        => GateNuGetConfig.StatRead = _ => (Me, ForeignGid, mode);

    public static void Stat(Func<string, (uint Uid, uint Gid, uint Mode)?> read) => GateNuGetConfig.StatRead = read;

    public static void HostLimitation(Func<string, string?> read) => GateNuGetConfig.HostLimitationRead = read;

    public void Dispose()
    {
        GateNuGetConfig.StatRead = null;
        GateNuGetConfig.HostLimitationRead = null;
        GateNuGetConfig.CreateDirectory = null;
        GateNuGetConfig.ResolvePath = null;
        GateNuGetConfig.DeleteDirectory = null;
    }
}
