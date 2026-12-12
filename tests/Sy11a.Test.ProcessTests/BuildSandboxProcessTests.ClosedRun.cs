using Sy11a.Gate;

namespace Sy11a.Test.ProcessTests;

// #1465, the review's gap: the closed /run inside the full restore chain (setpriv, the unshare anchor, pasta's own network
// namespace and bwrap). The host's entries under /run outside /run/user are absent there, /run is the sandbox's own tmpfs
// mounted read-only and refuses a new file, and /etc/resolv.conf - on a host that links it into /run, through the chain's
// hop the gate binds - reads the gate-written file. The host side is asserted first (the entries exist there, and the host's
// resolv.conf is not the gate's), so the row cannot pass on a host with nothing to close.
public sealed partial class BuildSandboxProcessTests
{
    // One verdict line per probe: "absent|present <entry>" for each positional argument, "mount:<fstype>:<options>" of the
    // topmost /run mount, "run-blocked|run-writable" for a new file in /run, and "resolv:<content>" of /etc/resolv.conf.
    private const string ClosedRunProbe = """
        for entry in "$@"; do
            if [ -e "$entry" ] || [ -L "$entry" ]; then echo "present $entry"; else echo "absent $entry"; fi
        done
        awk '$5 == "/run" { o = $6; t = $(NF-2) } END { print "mount:" t ":" o }' /proc/self/mountinfo
        if true > /run/sy11a-1465-restore 2>/dev/null; then echo run-writable; else echo run-blocked; fi
        echo "resolv:$(cat /etc/resolv.conf)"
        """;

    private const string ResolverSocket = "/run/systemd/resolve/io.systemd.Resolve";

    [Fact]
    public async Task RunAsync_InTheRestoreShape_RunIsClosedReadOnlyAndTheResolvConfIsTheGatesAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && Directory.Exists("/run"), "this host has no /run");
        // The folder the restore's resolv.conf mounts into (the chain's hop under /run) exists inside by design; its
        // neighbours do not, so it is left out and the resolver socket beside it is probed instead.
        string destination = BuildSandboxArguments.ResolvConfDestination();
        List<string> entries =
        [
            .. Directory.EnumerateFileSystemEntries("/run")
                .Where(entry => entry is not "/run/user" && !entry.Contains('\'', StringComparison.Ordinal)
                    && !destination.StartsWith(entry + "/", StringComparison.Ordinal)),
        ];
        if (Path.Exists(ResolverSocket) && destination.StartsWith("/run/systemd/", StringComparison.Ordinal))
        {
            entries.Add(ResolverSocket);
        }

        Assert.SkipWhen(entries.Count is 0, "this host has nothing under /run outside /run/user");
        string hostResolvConf = File.Exists("/etc/resolv.conf") ? await File.ReadAllTextAsync("/etc/resolv.conf", TestContext.Current.CancellationToken) : string.Empty;
        Assert.NotEqual(RestoreNetwork.ResolvConfContent, hostResolvConf, StringComparer.Ordinal);
        string body = "set --" + string.Concat(entries.Select(entry => " '" + entry + "'")) + "\n" + ClosedRunProbe;

        BuildProcessResult result = await RunInShapeAsync(TheRestoreShape, body, probeSource: null, probeArgument: null, TestContext.Current.CancellationToken);

        Assert.True(result.ExitCode is 0, "the restore-shaped probe failed: " + result.Output);
        string[] verdicts = [.. result.Output.Split('\n').Where(line => line.StartsWith("absent ", StringComparison.Ordinal)
            || line.StartsWith("present ", StringComparison.Ordinal) || line.StartsWith("run-", StringComparison.Ordinal) || line.StartsWith("resolv:", StringComparison.Ordinal)),];
        string[] expected = [.. entries.Select(entry => "absent " + entry), "run-blocked", "resolv:" + RestoreNetwork.ResolvConfContent.TrimEnd('\n')];
        Assert.Equal(expected, verdicts);
        string mount = Assert.Single(result.Output.Split('\n'), line => line.StartsWith("mount:", StringComparison.Ordinal));
        Assert.StartsWith("mount:tmpfs:ro", mount, StringComparison.Ordinal);
        Assert.False(File.Exists("/run/sy11a-1465-restore"), "the restore sandbox created a file in the host's /run");
    }
}
