using System.Runtime.Versioning;

namespace Sy11a.Test.ProcessTests;

// #1479: the small tier's real bwrap sandbox, through both runners (TestProcessRunner with `/bin/sh` and a probe script in
// place of dotnet and the test dll, StrykerRunner with `/bin/sh -c`). The sandbox has an IPC namespace of its own
// (`--unshare-ipc`, so the host user's System V shared memory and POSIX queues are out of reach), runs in a session of its
// own (`--new-session`, so it has no controlling terminal to push input into with TIOCSTI), and the child's stdin is a pipe
// of its own that reads end-of-file at once. Each row compares with the test host's own side, so it holds whatever the
// host's stdin or terminal is, and a host without a usable trusted bwrap skips (a skip is not a pass).
[SupportedOSPlatform("linux")]
public sealed class SmallTierSessionSandboxTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("test")]
    [InlineData("stryker")]
    public async Task RunAsync_InTheSmallTier_HasAnIpcNamespaceOfItsOwnAsync(string runner)
    {
        string? host = new FileInfo("/proc/self/ns/ipc").LinkTarget;
        Assert.SkipUnless(host is not null, "this host does not show the IPC namespace of a process");

        string output = await SmallTierProbe.RunAsync(_temp, runner, "echo \"ipc:$(readlink /proc/self/ns/ipc)\"");

        string ipc = Verdict(output, "ipc:");
        Assert.StartsWith("ipc:[", ipc, StringComparison.Ordinal);
        Assert.NotEqual(host, ipc, StringComparer.Ordinal);
    }

    // The shell runs in a session of its own, led inside the sandbox, and has
    // no controlling terminal (tty_nr 0). bwrap calls setsid() in the sandbox's own init, so the session id is a pid inside the
    // namespace (1, not the shell's). Without `--new-session` the session leader is outside the pid namespace, so the id
    // reads 0 there, whether or not the test host has a terminal.
    [Theory]
    [InlineData("test")]
    [InlineData("stryker")]
    public async Task RunAsync_InTheSmallTier_LeadsASessionOfItsOwnWithoutAControllingTerminalAsync(string runner)
    {
        const string probe = """
            set -- $(sed 's/.*) //' /proc/$$/stat)
            echo "session:pid=$$ sid=$4 tty=$5"
            """;

        string output = await SmallTierProbe.RunAsync(_temp, runner, probe);

        string session = Verdict(output, "session:");
        string[] fields = session.Split(' ');
        Assert.Equal(3, fields.Length);
        Assert.NotEqual("sid=0", fields[1], StringComparer.Ordinal);
        Assert.Equal("tty=0", fields[2]);
    }

    // The child's stdin is a pipe of its own, not the test host's stdin (a terminal, /dev/null or an inherited pipe), and a
    // read ends at once with nothing. The read is bounded by `timeout`, so an inherited stdin that never ends fails the row
    // with 124 rather than hanging it.
    [Theory]
    [InlineData("test")]
    [InlineData("stryker")]
    public async Task RunAsync_InTheSmallTier_GivesTheChildAStdinOfItsOwnThatEndsAtOnceAsync(string runner)
    {
        string host = new FileInfo("/proc/self/fd/0").LinkTarget ?? "none";
        const string probe = """
            echo "stdin:$(readlink /proc/self/fd/0)"
            read_bytes=$(timeout 5 head -c1)
            echo "read:rc=$? bytes=${#read_bytes}"
            """;

        string output = await SmallTierProbe.RunAsync(_temp, runner, probe);

        string stdin = Verdict(output, "stdin:");
        Assert.StartsWith("pipe:[", stdin, StringComparison.Ordinal);
        Assert.NotEqual(host, stdin, StringComparer.Ordinal);
        Assert.Equal("rc=0 bytes=0", Verdict(output, "read:"));
    }

    private static string Verdict(string output, string prefix) => SmallTierProbe.Verdict(output, prefix);
}
