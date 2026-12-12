namespace Sy11a.Gate;

// #1438 (b): a restore sandbox's own network (BuildSandbox.OwnNetwork). The
// restore fetches from NuGet, so it cannot run under --unshare-net, and the
// host's network namespace would hand repository code the host's abstract
// unix sockets (the X server and XTEST, the session manager's ICE socket)
// and every loopback listener. The restore therefore runs under
// `setpriv --pdeathsig KILL -- unshare --user --map-current-user --pid
// --fork --kill-child --mount-proc -- unshare --kill-child -- pasta ...
// -- bwrap ...` (BuildSandboxArguments.RestoreNetworkPrefix): the two
// unshares are the chain's lifetime anchor (pasta clears the parent-death
// signal setpriv sets when it changes its credentials, so the anchor
// holds a PID namespace whose init dies with the gate's starting thread
// and takes pasta and the sandbox under it along - the PR #1471 review's
// M1), pasta makes a user and a network namespace with a user-mode
// stack, bwrap runs inside it without --unshare-net and maps the host
// user's real ids back (--unshare-user --uid --gid, every capability
// dropped), and the gate-written resolv.conf (ResolvConfPath, bound
// read-only over /etc/resolv.conf) names pasta's DNS forwarder, the one
// resolver the namespace reaches.
//
// The programs are the decision's resolved, trusted, probed paths
// (RestoreNetworkPrograms). Prepare writes the resolv.conf into a
// directory the gate owns (the restore's run directory, or a probe's own
// temporary directory) before the sandbox starts.
public sealed record RestoreNetwork(
    string SetprivPath,
    string UnsharePath,
    string PastaPath,
    string ResolvConfPath)
{
    // pasta's DNS forwarder (--dns-forward): an address no host service
    // listens on, which pasta answers by relaying to the host's resolver.
    public const string DnsForwardAddress = "169.254.1.1";

    public const string ResolvConfFileName = "resolv.conf";

    // The resolv.conf the sandbox sees: pasta's forwarder and nothing else.
    public const string ResolvConfContent = "nameserver " + DnsForwardAddress + "\n";

    // The refusal of a sandbox decision that carries no network programs
    // for a restore (the lint's and sy11a-arch's restore plans): fail
    // closed, never the host's network instead.
    public const string MissingProgramsMessage =
        "the sandbox decision carries no network programs (setpriv, unshare, pasta) for the restore; on Linux the gate does not restore without a network namespace of its own (decision 0009, #1438)";

    // Writes `<directory>/resolv.conf` and answers the network that binds
    // it. The file is created fresh (an earlier one is deleted first, and
    // the create refuses an entry that exists - a link the previous
    // sandbox of the run planted in the writable run directory is never
    // followed by the gate's write). A directory that cannot hold it is
    // the plan's BuildSandboxException (SY-SANDBOX), naming the file.
    public static RestoreNetwork Prepare(RestoreNetworkPrograms programs, string directory)
    {
        ArgumentNullException.ThrowIfNull(programs);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string resolvConf = Path.Combine(directory, ResolvConfFileName);
        WriteResolvConf(resolvConf);
        return new RestoreNetwork(programs.SetprivPath, programs.UnsharePath, programs.PastaPath, resolvConf);
    }

    // Writes the resolv.conf again, fresh, before a second sandbox of the
    // same plan starts (the lint's restore retry): the first restore ran
    // with the run directory writable and may have replaced the file.
    public void RewriteResolvConf() => WriteResolvConf(ResolvConfPath);

    private static void WriteResolvConf(string resolvConf)
    {
        try
        {
            File.Delete(resolvConf);
            using FileStream stream = new(resolvConf, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using StreamWriter writer = new(stream);
            writer.Write(ResolvConfContent);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BuildSandboxException(
                $"the restore sandbox's resolv.conf {resolvConf} cannot be written: {ex.Message}; the restore does not run without its own network (decision 0009, #1438)", ex);
        }
    }
}
