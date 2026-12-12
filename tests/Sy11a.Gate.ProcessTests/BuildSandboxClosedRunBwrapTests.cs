using System.Globalization;
using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1465 in a real bwrap: the build sandbox closes all of /run with a tmpfs of its own, remounted read-only. What the host has
/// under /run outside the user's runtime directory (the Docker and libvirt sockets, the system D-Bus, systemd-resolved's
/// io.systemd.Resolve socket) is absent inside, so nss-resolve answers nothing in a sandbox with no network; /run is the
/// sandbox's own read-only tmpfs; a writable bind under /run/user/&lt;uid&gt;/ stays writable after the remount. A shell script
/// stands in for <c>dotnet</c>. Every row asserts the host side first (the entry exists, the host resolves the name) and skips
/// where the host lacks it, so no row passes on a host that has nothing to close. Skips on a host without a trusted, working
/// bwrap, as the neighbouring real-bwrap rows do. On the base commit (24efdda08) the absence rows, the DNS row and the
/// read-only row fail (only /run/user was closed); the writable-bind row passes there by design (a regression guard for the
/// remount). The stdin rows (#1481) run the same fake dotnet in the sandbox and on the host and fail on the base commit
/// (69ac8d8ab), where the build inherited the test host's fd 0.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class BuildSandboxClosedRunBwrapTests : IDisposable
{
    private readonly string _directory = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-closed-run-").FullName);

    private string? _runtimeFolder;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
        if (_runtimeFolder is null || !Directory.Exists(_runtimeFolder))
        {
            return;
        }

        Directory.Delete(_runtimeFolder, recursive: true);
    }

    // Runs `body` as the build's command: in the build sandbox (the fixture folder and `writable` bound writable) when
    // `bubblewrap` is given, else on the host.
    private async Task<BuildProcessResult> RunAsync(string body, string? bubblewrap, params string[] writable)
    {
        string script = Path.Combine(_directory, "fake-dotnet.sh");
        await File.WriteAllTextAsync(script, "#!/bin/sh\n" + body + "\n", Token);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        BuildSandbox? sandbox = bubblewrap is null ? null : new BuildSandbox([], [_directory, .. writable], bubblewrap);
        return await BuildProcess.RunAsync(script, [], _directory, environment: null, sandbox, Token);
    }

    // One "absent <path>" or "present <path>" line per path, as the sandbox sees it (a dangling link counts as present).
    private static string ProbeScript(IEnumerable<string> paths)
    {
        return string.Concat(paths.Select(path =>
            "if [ -e '" + path + "' ] || [ -L '" + path + "' ]; then echo 'present " + path + "'; else echo 'absent " + path + "'; fi\n"));
    }

    // Runs `body` in the build sandbox (`writable` bound writable too) and asserts that it exited 0, printed every `expected`
    // text and none of the `unexpected` ones.
    private async Task ProbeInsideAsync(string body, string bubblewrap, IReadOnlyList<string> expected, IReadOnlyList<string> unexpected, params string[] writable)
    {
        BuildProcessResult result = await RunAsync(body, bubblewrap, writable);

        Assert.Equal(0, result.ExitCode);
        Assert.All(expected, text => Assert.Contains(text, result.Output, StringComparison.Ordinal));
        Assert.All(unexpected, text => Assert.DoesNotContain(text, result.Output, StringComparison.Ordinal));
    }

    private static string[] AbsentLines(IEnumerable<string> paths) => [.. paths.Select(path => "absent " + path)];

    // The host's runtime sockets the old /run/user tmpfs left open, each through /run and the legacy /var/run spelling.
    [Theory]
    [InlineData("/run/docker.sock")]
    [InlineData("/run/libvirt")]
    [InlineData("/run/dbus/system_bus_socket")]
    [InlineData("/run/systemd/resolve/io.systemd.Resolve")]
    [InlineData("/run/systemd")]
    public async Task InABuildSandbox_AHostEntryUnderRun_IsAbsentAsync(string path)
    {
        Assert.SkipUnless(Path.Exists(path), $"this host has no {path}");
        List<string> paths = [path];
        if (PathHelper.ResolveFinal("/var/run") is "/run")
        {
            paths.Add("/var/run" + path["/run".Length..]);
        }

        string bubblewrap = await ToolPlanFixture.BubblewrapOrSkipAsync(_directory, Token);

        await ProbeInsideAsync(ProbeScript(paths), bubblewrap, AbsentLines(paths), ["present "]);
    }

    // Every entry the host has directly under /run - /run/user included, which nothing in this plan binds under unless the
    // fixture folder lies there - is absent.
    [Fact]
    public async Task InABuildSandbox_EveryHostEntryUnderRun_IsAbsentAsync()
    {
        Assert.SkipUnless(Directory.Exists("/run"), "this host has no /run");
        List<string> entries =
        [
            .. Directory.EnumerateFileSystemEntries("/run")
                .Where(entry => !entry.Contains('\'', StringComparison.Ordinal) && !(_directory + "/").StartsWith(entry + "/", StringComparison.Ordinal)),
        ];
        Assert.SkipWhen(entries.Count is 0, "this host has nothing under /run");

        string bubblewrap = await ToolPlanFixture.BubblewrapOrSkipAsync(_directory, Token);

        await ProbeInsideAsync(ProbeScript(entries), bubblewrap, AbsentLines(entries), ["present "]);
    }

    // systemd-resolved's socket was a DNS channel out of the build's empty network namespace (nss-resolve answers through it):
    // the host resolves the name, the build sandbox does not.
    [Fact]
    public async Task InABuildSandbox_TheHostsResolverSocketAnswersNothingAsync()
    {
        Assert.SkipUnless(File.Exists("/usr/bin/getent"), "this host has no getent");
        Assert.SkipUnless(Path.Exists("/run/systemd/resolve/io.systemd.Resolve"), "this host runs no systemd-resolved");
        string bubblewrap = await ToolPlanFixture.BubblewrapOrSkipAsync(_directory, Token);
        const string Lookup = "getent hosts api.nuget.org >/dev/null 2>&1\necho \"getent:$?\"";
        BuildProcessResult host = await RunAsync(Lookup, bubblewrap: null);
        Assert.SkipUnless(host.Output.Contains("getent:0", StringComparison.Ordinal), "this host does not resolve api.nuget.org: " + host.Output);

        await ProbeInsideAsync(Lookup, bubblewrap, ["getent:"], ["getent:0"]);
    }

    // /run is the sandbox's own tmpfs, read-only: its topmost mount is a tmpfs mounted "ro", and nothing can be created there.
    [Fact]
    public async Task InABuildSandbox_RunIsAReadOnlyTmpfsOfItsOwnAsync()
    {
        Assert.SkipUnless(Directory.Exists("/run"), "this host has no /run");
        string bubblewrap = await ToolPlanFixture.BubblewrapOrSkipAsync(_directory, Token);
        const string Probe = "awk '$5 == \"/run\" { o = $6; t = $(NF-2) } END { print \"run:\" t \":\" o }' /proc/self/mountinfo\n"
            + "if true > /run/sy11a-1465 2>/dev/null; then echo run-writable; else echo run-blocked; fi";

        await ProbeInsideAsync(Probe, bubblewrap, ["run:tmpfs:ro", "run-blocked"], ["run-writable"]);

        Assert.False(File.Exists("/run/sy11a-1465"), "the sandbox created a file in the host's /run");
    }

    // The remount is not recursive: a writable bind strictly under the user's runtime directory stays writable inside.
    [Fact]
    public async Task InABuildSandbox_AWritableBindUnderTheUsersRuntimeDirectory_StaysWritableAsync()
    {
        string bubblewrap = await ToolPlanFixture.BubblewrapOrSkipAsync(_directory, Token);
        string folder = RuntimeFolder();
        string file = Path.Combine(folder, "written");

        await ProbeInsideAsync("if echo x > '" + file + "'; then echo wrote; else echo blocked; fi", bubblewrap, ["wrote"], ["blocked"], folder);

        Assert.Equal("x\n", await File.ReadAllTextAsync(file, Token));
    }

    // #1481: the build's fd 0 - inside bwrap, which hands fds 0-2 through, and on the host - is a pipe of the run's own that
    // ends at once, never the test host's stdin (a terminal sy11a-lint runs from, or the runner's pipe). On the base commit the
    // child held the host's fd 0: /dev/null under local-ci fails the pipe check, an inherited pipe fails the comparison, a
    // terminal fails both and the bounded read times out (exit 124). The read is bounded inside (timeout 5) and the run
    // outside, so no row can hang on an open stdin.
    [Fact]
    public async Task InABuildSandbox_StandardInputIsAnEmptyPipeOfItsOwnAsync()
    {
        string bubblewrap = await ToolPlanFixture.BubblewrapOrSkipAsync(_directory, Token);

        Assert.Equal(0, await AssertEmptyPipeOfItsOwnAsync(bubblewrap));
    }

    [Fact]
    public async Task OnTheHost_TheBuildsStandardInputIsAnEmptyPipeOfItsOwnAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the fd 0 probe reads /proc");

        Assert.Equal(0, await AssertEmptyPipeOfItsOwnAsync(bubblewrap: null));
    }

    // The shared fd 0 probe (StandardInputProbe) as the build's command; its files lie in the fixture folder, which the
    // sandbox binds writable. Answers the build's exit code for the caller's check.
    private async Task<int> AssertEmptyPipeOfItsOwnAsync(string? bubblewrap)
    {
        StandardInputProbe probe = new(_directory);

        BuildProcessResult result = await RunAsync(probe.Script, bubblewrap).WaitAsync(TimeSpan.FromSeconds(60), TimeProvider.System, Token);

        await probe.AssertEmptyPipeOfItsOwnAsync(Token);
        return result.ExitCode;
    }

    // A fresh folder under /run/user/<real uid>, removed on dispose; skipped where the host has no writable one.
    private string RuntimeFolder()
    {
        string runtime = "/run/user/" + RealUserIdentity.UserId().ToString(CultureInfo.InvariantCulture);
        Assert.SkipUnless(Directory.Exists(runtime), $"this host has no {runtime}");
        string folder = Path.Combine(runtime, "sy11a-closed-run-" + Guid.NewGuid().ToString("N"));
        try
        {
            _runtimeFolder = Directory.CreateDirectory(folder).FullName;
        }
        catch (UnauthorizedAccessException)
        {
            Assert.Skip($"{runtime} is not writable here");
        }

        return folder;
    }
}
