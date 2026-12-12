namespace Sy11a.Gate.Tests;

// The bwrap argument sequence of the gate's build sandbox (decision 0009, R-084): the order is the
// contract (writable binds after the tmpfs, read-only binds last), so it is pinned exactly.
public sealed partial class BuildSandboxArgumentsTests
{
    // #1465: all of /run is closed (the /run/user tmpfs before it), and remounted read-only after the last bind; a host without
    // /run gets neither.
    private static string[] RunTmpfs() => Directory.Exists("/run") ? ["--tmpfs", "/run"] : [];

    private static string[] RunRemount() => Directory.Exists("/run") ? ["--remount-ro", "/run"] : [];

    // #1474: the /dev/shm and /dev/mqueue mounts, after the seed and the folders above $HOME (SandboxArgumentExpectations).
    private static string[] DeviceIpc() => SandboxArgumentExpectations.DeviceIpc();

    // The bwrap the sandbox value carries (#951): the argument list never names it — the caller starts it — so any path pins the list.
    private const string Bubblewrap = "/usr/bin/bwrap";

    [Fact]
    public void Build_PinsTheExactSequenceWithWritableBindsBeforeReadOnlyBinds()
    {
        using TempDirectory temp = new();
        string writable = temp.Combine("run");
        string readOnly = temp.Combine("trusted");
        _ = Directory.CreateDirectory(writable);
        _ = Directory.CreateDirectory(readOnly);

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([readOnly], [writable], Bubblewrap), "/work/dir", "/usr/bin/dotnet", ["build", "x.slnx"]);

        string[] expected =
        [
            "--unshare-pid", "--unshare-ipc", "--unshare-net", "--new-session", "--die-with-parent",
            "--dev-bind", "/", "/",
            .. DeviceIpc(),
            "--proc", "/proc",
            "--tmpfs", "/tmp",
            .. RunTmpfs(),
            "--bind", writable, writable,
            "--ro-bind", readOnly, readOnly,
            .. RunRemount(),
            "--setenv", "TMPDIR", "/tmp",
            "--setenv", "DOTNET_EnableDiagnostics", "0",
            "--setenv", "XDG_RUNTIME_DIR", "/tmp",
            "--chdir", "/work/dir",
            "--",
            "/usr/bin/dotnet", "build", "x.slnx",
        ];
        Assert.Equal(expected, arguments, StringComparer.Ordinal);
    }

    // #1437, #1438 part b: a sandbox that does not name a network of its own gets no network at all - the abstract unix sockets
    // (the host's X server, the session manager's ICE socket) live in the network namespace, and no tmpfs closes them. The
    // flag rides with the other closed side channels: right after --unshare-ipc, before --new-session.
    [Fact]
    public void Build_ADefaultSandbox_UnsharesTheNetworkRightAfterTheIpcNamespace()
    {
        BuildSandbox sandbox = new([], [], Bubblewrap);

        List<string> list = [.. BuildSandboxArguments.Build(sandbox, "/w", "dotnet", [])];

        Assert.Null(sandbox.OwnNetwork);
        Assert.Equal(["--unshare-pid", "--unshare-ipc", "--unshare-net", "--new-session", "--die-with-parent"], list.GetRange(0, 5));
        Assert.Equal(1, list.Count(argument => string.Equals(argument, "--unshare-net", StringComparison.Ordinal)));
    }

    // #1017, #962: the sandbox sets XDG_RUNTIME_DIR=/tmp. .NET keeps a named Mutex's state under that variable, and with it unset
    // the runtime falls back to ~/.dotnet/corefx - closed here (the restore's read-only $HOME, the build's read-only SDK root) -
    // so a named Mutex in sandboxed code would abort there. The value is the sandbox's OWN tmpfs (the one closed over /tmp), so the
    // named-mutex state never leaves the sandbox, and it is never a path under the host's /run (/run/user before #1465), whose
    // sockets stay hidden behind the second tmpfs. The environment flags come as one block - TMPDIR, since #1473
    // DOTNET_EnableDiagnostics=0, then XDG_RUNTIME_DIR - and the restore and the build share this builder, so both sandboxes get it.
    [Fact]
    public void Build_SetsTheRuntimeDirectoryToTheSandboxesOwnTmpfsAtTheEndOfTheEnvironmentBlock()
    {
        using TempDirectory temp = new();
        string home = temp.Combine("home");
        _ = Directory.CreateDirectory(home);

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([], [], Bubblewrap, new RestoreHome(home, [])), "/w", "dotnet", []);
        List<string> list = [.. arguments];

        int tempDirectory = list.IndexOf("TMPDIR");
        int runtimeDirectory = list.IndexOf("XDG_RUNTIME_DIR");
        Assert.True(tempDirectory >= 0, "the temp directory is not set.");
        Assert.Equal(["/tmp", "--setenv", "DOTNET_EnableDiagnostics", "0", "--setenv"], list.GetRange(tempDirectory + 1, 5));
        Assert.Equal(tempDirectory + 6, runtimeDirectory);
        Assert.Equal("/tmp", list[runtimeDirectory + 1]);
        Assert.True(runtimeDirectory < list.IndexOf("--chdir"), "the runtime directory is set before the working directory.");
        Assert.DoesNotContain("/run", list[runtimeDirectory + 1], StringComparison.Ordinal);
    }

    [Fact]
    public void Build_AReadOnlyPathInsideAWritableOne_IsBoundAfterIt()
    {
        using TempDirectory temp = new();
        string inner = temp.Combine("outer", "inner");
        _ = Directory.CreateDirectory(inner);

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([inner], [temp.Combine("outer")], Bubblewrap), "/w", "dotnet", []);

        List<string> list = [.. arguments];
        Assert.True(list.IndexOf("--bind") < list.IndexOf("--ro-bind"));
        Assert.True(list.IndexOf("--ro-bind", list.IndexOf("--dev-bind") + 1) > list.IndexOf("--tmpfs"));
    }

    [Fact]
    public void Build_DropsDuplicatePathsKeepingTheFirstOccurrenceOrder()
    {
        using TempDirectory temp = new();
        string a = temp.Combine("a");
        string b = temp.Combine("b");
        _ = Directory.CreateDirectory(a);
        _ = Directory.CreateDirectory(b);

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([b, a, b], [a, a], Bubblewrap), "/w", "dotnet", []);

        List<string> list = [.. arguments];
        Assert.Equal(1, list.Count(x => string.Equals(x, "--bind", StringComparison.Ordinal)));
        Assert.Equal(2, list.Count(x => string.Equals(x, "--ro-bind", StringComparison.Ordinal)));
        int first = list.IndexOf(b);
        Assert.True(first < list.IndexOf(a, list.IndexOf("--ro-bind", first)));
    }

    [Fact]
    public void Build_AMissingWritablePath_IsSkippedSilently()
    {
        using TempDirectory temp = new();

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([], [temp.Combine("missing")], Bubblewrap), "/w", "dotnet", []);

        Assert.DoesNotContain(arguments, a => string.Equals(a, "--bind", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_AMissingReadOnlyPath_ThrowsABuildSandboxExceptionNamingThePath()
    {
        using TempDirectory temp = new();
        string missing = temp.Combine("no-such-trusted-root");

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => BuildSandboxArguments.Build(new BuildSandbox([missing], [], Bubblewrap), "/w", "dotnet", []));

        Assert.Contains(missing, exception.Message, StringComparison.Ordinal);
    }

    // Decision 0009 as amended 2026-10-28 (#962): the real $HOME of the restore sandbox is bound read-only BEFORE the
    // writable binds - a later bind at a shallower path would cover the writable binds of a root under $HOME and turn them
    // read-only.
    [Fact]
    public void Build_ARestoreHome_BindsItReadOnlyBeforeTheWritableBinds()
    {
        using TempDirectory temp = new();
        string home = temp.Combine("home");
        string writable = temp.Combine("run");
        string throwaway = temp.Combine("throwaway");
        _ = Directory.CreateDirectory(home);
        _ = Directory.CreateDirectory(writable);
        _ = Directory.CreateDirectory(throwaway);
        _ = Directory.CreateDirectory(Path.Combine(home, ".dotnet"));

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([], [writable], Bubblewrap, new RestoreHome(home, [new ThrowawayBind(throwaway, Path.Combine(home, ".dotnet"))])),
            "/work/dir", "/usr/bin/dotnet", ["build"]);

        List<string> list = [.. arguments];
        int homeBind = list.IndexOf(home);
        Assert.Equal("--ro-bind", list[homeBind - 1]);
        Assert.True(homeBind < list.IndexOf("--bind"), "the read-only $HOME must come before the writable binds.");
    }

    // The throwaway binds mount between the writable and the read-only stage: each nests inside the read-only $HOME (writable
    // at its own path, read-only everywhere else under $HOME), and a read-only root under a throwaway path still shows the
    // real, read-only directory inside the throwaway.
    [Fact]
    public void Build_TheThrowawayBindsComeBetweenTheWritableAndTheReadOnlyStage()
    {
        using TempDirectory temp = new();
        string home = temp.Combine("home");
        string writable = temp.Combine("run");
        string readOnly = temp.Combine("trusted");
        string throwaway = temp.Combine("throwaway");
        _ = Directory.CreateDirectory(home);
        _ = Directory.CreateDirectory(writable);
        _ = Directory.CreateDirectory(readOnly);
        _ = Directory.CreateDirectory(throwaway);
        _ = Directory.CreateDirectory(Path.Combine(home, ".dotnet"));

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([readOnly], [writable], Bubblewrap, new RestoreHome(home, [new ThrowawayBind(throwaway, Path.Combine(home, ".dotnet"))])),
            "/work/dir", "/usr/bin/dotnet", []);

        List<string> list = [.. arguments];
        int writableBind = list.IndexOf("--bind");
        int throwawayBind = list.IndexOf(throwaway);
        int readOnlyStage = list.IndexOf("--ro-bind", throwawayBind);
        Assert.True(writableBind < throwawayBind, "the throwaway binds must come after the writable binds.");
        Assert.True(throwawayBind < readOnlyStage, "the throwaway binds must come before the read-only stage.");
    }

    // A throwaway whose source is gone fails closed: the bind is never dropped, or the restore would write into the real,
    // read-only $HOME with a cause no report names.
    [Fact]
    public void Build_AMissingThrowawaySource_ThrowsABuildSandboxExceptionNamingThePath()
    {
        using TempDirectory temp = new();
        string home = temp.Combine("home");
        string mountPoint = Path.Combine(home, ".dotnet");
        _ = Directory.CreateDirectory(mountPoint);
        string missing = temp.Combine("no-such-throwaway");

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => BuildSandboxArguments.Build(
                new BuildSandbox([], [], Bubblewrap, new RestoreHome(home, [new ThrowawayBind(missing, mountPoint)])),
                "/w", "dotnet", []));

        Assert.Contains(missing, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_AMissingThrowawayMountPoint_ThrowsABuildSandboxExceptionNamingThePath()
    {
        using TempDirectory temp = new();
        string home = temp.Combine("home");
        string throwaway = temp.Combine("throwaway");
        _ = Directory.CreateDirectory(home);
        _ = Directory.CreateDirectory(throwaway);
        string mountPoint = Path.Combine(home, ".dotnet");

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => BuildSandboxArguments.Build(
                new BuildSandbox([], [], Bubblewrap, new RestoreHome(home, [new ThrowawayBind(throwaway, mountPoint)])),
                "/w", "dotnet", []));

        Assert.Contains(mountPoint, exception.Message, StringComparison.Ordinal);
    }

    // The read-only $HOME is never dropped: a $HOME that does not exist fails closed like any missing read-only path.
    [Fact]
    public void Build_AMissingRestoreHome_ThrowsABuildSandboxExceptionNamingThePath()
    {
        using TempDirectory temp = new();
        string missing = temp.Combine("no-such-home");

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => BuildSandboxArguments.Build(
                new BuildSandbox([], [], Bubblewrap, new RestoreHome(missing, [])),
                "/w", "dotnet", []));

        Assert.Contains(missing, exception.Message, StringComparison.Ordinal);
    }

    // The read-only $HOME is bound ONCE (#962's double-bind fix): the plan keeps it in its read-only list, and this stage
    // skips that entry - a second --ro-bind at the same path would stack over the throwaway binds mounted inside it and
    // hide them.
    [Fact]
    public void Build_ABindThatListsTheRestoreHome_BindsItOnlyOnce()
    {
        using TempDirectory temp = new();
        string home = temp.Combine("home");
        string writable = temp.Combine("run");
        string throwaway = temp.Combine("throwaway");
        _ = Directory.CreateDirectory(home);
        _ = Directory.CreateDirectory(writable);
        _ = Directory.CreateDirectory(throwaway);
        _ = Directory.CreateDirectory(Path.Combine(home, ".dotnet"));

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([home], [writable], Bubblewrap, new RestoreHome(home, [new ThrowawayBind(throwaway, Path.Combine(home, ".dotnet"))])),
            "/work/dir", "/usr/bin/dotnet", ["build"]);

        Assert.Equal(1, HomeBindCount([.. arguments], home));
    }

    // The build's sandbox mounts the run's .nuget throwaway read-only at its real $HOME path (M-3, #962): the build
    // loads its analyzers from the packages the restore wrote into the throwaway.
    [Fact]
    public void Build_AReadOnlyThrowawayBind_BindsItReadOnlyAtItsHomePath()
    {
        using TempDirectory temp = new();
        string throwaway = temp.Combine("throwaway");
        string mountPoint = temp.Combine("home", ".nuget");
        _ = Directory.CreateDirectory(throwaway);
        _ = Directory.CreateDirectory(mountPoint);

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([], [], Bubblewrap, ReadOnlyThrowawayBinds: [new ThrowawayBind(throwaway, mountPoint)]),
            "/work/dir", "/usr/bin/dotnet", ["build"]);

        List<string> list = [.. arguments];
        int bind = list.IndexOf(throwaway);
        Assert.True(bind > 0 && list[bind - 1] is "--ro-bind", "the throwaway is not bound read-only.");
        Assert.Equal(mountPoint, list[bind + 1]);
    }

    // The plan of one refusal shape: the sandbox, the working directory and the arguments handed to Build, and the two paths
    // the refusal must name (the offending root or working directory, and the mount destination it lies under).
    private sealed record RefusedPlan(BuildSandbox Sandbox, string WorkingDirectory, string[] Arguments, string Offender, string Destination);

    private static RefusedPlan RefusedPlanOf(TempDirectory temp, string shape)
    {
        string home = temp.Combine("home");
        string echo = Path.Combine(home, ".nuget");
        string cache = Path.Combine(echo, "http-cache");
        string throwaway = temp.Combine("throwaway");
        if (shape is "echo")
        {
            string root = Path.Combine(echo, "checkout");
            return new RefusedPlan(
                new BuildSandbox([], [root], Bubblewrap, ReadOnlyThrowawayBinds: [new ThrowawayBind(throwaway, echo)]),
                "/work/dir",
                ["build"],
                root,
                echo);
        }

        if (shape is "restore-throwaway")
        {
            string root = Path.Combine(echo, "checkout");
            return new RefusedPlan(
                new BuildSandbox([], [root], Bubblewrap, new RestoreHome(home, [new ThrowawayBind(throwaway, echo)])),
                "/work/dir",
                ["restore"],
                root,
                echo);
        }

        if (shape is "working-directory")
        {
            _ = Directory.CreateDirectory(throwaway);
            _ = Directory.CreateDirectory(echo);
            string workingDirectory = echo + "/checkout";
            return new RefusedPlan(
                new BuildSandbox([], [], Bubblewrap, ReadOnlyThrowawayBinds: [new ThrowawayBind(throwaway, echo)]),
                workingDirectory,
                ["build"],
                workingDirectory,
                echo);
        }

        string cacheRoot = Path.Combine(cache, "checkout");
        RestoreHome cacheHome = shape is "cache-throwaway"
            ? new RestoreHome(home, [], HttpCacheThrowaway: new ThrowawayBind(throwaway, cache))
            : new RestoreHome(home, [], HttpCacheOverlay: new ThrowawayBind(cache, cache));
        Assert.True(shape is "cache-throwaway" or "cache-overlay", shape);
        return new RefusedPlan(new BuildSandbox([], [cacheRoot], Bubblewrap, cacheHome), "/work/dir", ["restore"], cacheRoot, cache);
    }

    // #1042 (M-3): a writable root (or the working directory) STRICTLY inside a mount destination cannot be served by any
    // bind order (the mount covers it, or a planted link puts it over an echoed package): the plan is refused, naming the
    // root and the destination. One row per way the destination is declared: the echo bind, a restore home's throwaway, and
    // the HTTP cache's throwaway and overlay.
    [Theory]
    [InlineData("echo")]
    [InlineData("restore-throwaway")]
    [InlineData("working-directory")]
    [InlineData("cache-throwaway")]
    [InlineData("cache-overlay")]
    public void Build_AWritableRootOrWorkingDirectoryUnderAMountDestination_IsRefused(string shape)
    {
        using TempDirectory temp = new();
        RefusedPlan plan = RefusedPlanOf(temp, shape);

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => BuildSandboxArguments.Build(plan.Sandbox, plan.WorkingDirectory, "/usr/bin/dotnet", plan.Arguments));

        Assert.Contains(plan.Offender, exception.Message, StringComparison.Ordinal);
        Assert.Contains(plan.Destination, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_AnUnnormalisedWritableRootUnderTheEchoDestination_IsRefused()
    {
        using TempDirectory temp = new();
        string mountPoint = temp.Combine("home", ".nuget");
        string spelled = temp.Combine("home", "other", "..", ".nuget", "checkout") + "/";
        string throwaway = temp.Combine("throwaway");
        _ = Directory.CreateDirectory(throwaway);
        _ = Directory.CreateDirectory(mountPoint);

        _ = Assert.Throws<BuildSandboxException>(() => BuildSandboxArguments.Build(
            new BuildSandbox([], [spelled], Bubblewrap, ReadOnlyThrowawayBinds: [new ThrowawayBind(throwaway, mountPoint + "/")]),
            "/work/dir", "/usr/bin/dotnet", ["build"]));
    }

    [Fact]
    public void Build_TwoEchoes_RefuseARootUnderTheSecondOne()
    {
        using TempDirectory temp = new();
        string first = temp.Combine("home", ".nuget");
        string second = temp.Combine("home", ".dotnet");

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(() => BuildSandboxArguments.Build(
            new BuildSandbox(
                [],
                [Path.Combine(second, "checkout")],
                Bubblewrap,
                ReadOnlyThrowawayBinds: [new ThrowawayBind(temp.Combine("t1"), first), new ThrowawayBind(temp.Combine("t2"), second)]),
            "/work/dir", "/usr/bin/dotnet", ["build"]));

        Assert.Contains(second, exception.Message, StringComparison.Ordinal);
    }

    // A root EQUAL to the destination is the mount's own path, and a writable ANCESTOR is the stage the mount nests
    // inside (the echo stays after it): neither is refused, and the ancestor is not re-bound after the echo.
    [Fact]
    public void Build_AWritableRootEqualToTheEchoDestination_IsNotRefused()
    {
        using TempDirectory temp = new();
        string throwaway = temp.Combine("throwaway");
        string mountPoint = temp.Combine("home", ".nuget");
        _ = Directory.CreateDirectory(throwaway);
        _ = Directory.CreateDirectory(mountPoint);

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([], [mountPoint], Bubblewrap, ReadOnlyThrowawayBinds: [new ThrowawayBind(throwaway, mountPoint)]),
            "/work/dir", "/usr/bin/dotnet", ["build"]);

        Assert.Contains(throwaway, arguments, StringComparer.Ordinal);
    }

    // #1070's nit: containment is by whole path segment, never by string prefix - a writable root /x/ab is not inside the
    // mount destination /x/a, and /x/a/.nuget2 is not inside /x/a/.nuget.
    [Theory]
    [InlineData("a", "ab")]
    [InlineData("a/.nuget", "a/.nuget2")]
    public void Build_AWritableRootThatOnlySharesAStringPrefixWithTheEchoDestination_IsNotRefused(string destination, string sibling)
    {
        using TempDirectory temp = new();
        string throwaway = temp.Combine("throwaway");
        string mountPoint = temp.Combine(destination.Split('/'));
        string writable = temp.Combine(sibling.Split('/'));
        _ = Directory.CreateDirectory(throwaway);
        _ = Directory.CreateDirectory(mountPoint);
        _ = Directory.CreateDirectory(writable);

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([], [writable], Bubblewrap, ReadOnlyThrowawayBinds: [new ThrowawayBind(throwaway, mountPoint)]),
            "/work/dir", "/usr/bin/dotnet", ["build"]);

        Assert.Contains(writable, arguments, StringComparer.Ordinal);
        Assert.Contains(throwaway, arguments, StringComparer.Ordinal);
    }

    [Fact]
    public void Build_AWritableAncestorOfTheEchoDestination_IsNotRefusedAndNotBoundAgainAfterTheEcho()
    {
        using TempDirectory temp = new();
        string throwaway = temp.Combine("throwaway");
        string home = temp.Combine("home");
        string mountPoint = temp.Combine("home", ".nuget");
        _ = Directory.CreateDirectory(throwaway);
        _ = Directory.CreateDirectory(mountPoint);

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([], [home], Bubblewrap, ReadOnlyThrowawayBinds: [new ThrowawayBind(throwaway, mountPoint)]),
            "/work/dir", "/usr/bin/dotnet", ["build"]);
        List<string> list = [.. arguments];

        int echo = list.IndexOf(throwaway);
        Assert.True(echo > 0, "the echo is gone.");
        Assert.Equal(2, list.Count(entry => entry == home));
        Assert.True(list.LastIndexOf(home) < echo, "the ancestor is bound after the echo.");
    }

    // A read-only throwaway echo whose source is gone fails closed: the bind is never dropped, or the build would load its
    // analyzers from an empty real root with a cause no report names.
    [Fact]
    public void Build_AMissingReadOnlyThrowawaySource_ThrowsABuildSandboxExceptionNamingThePath()
    {
        using TempDirectory temp = new();
        string mountPoint = temp.Combine("home", ".nuget");
        _ = Directory.CreateDirectory(mountPoint);
        string missing = temp.Combine("no-such-throwaway");

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => BuildSandboxArguments.Build(
                new BuildSandbox([], [], Bubblewrap, ReadOnlyThrowawayBinds: [new ThrowawayBind(missing, mountPoint)]),
                "/w", "dotnet", []));

        Assert.Contains(missing, exception.Message, StringComparison.Ordinal);
    }

    // The same for the mount point: bwrap resolves the destination on the host, so a missing one fails the sandbox.
    [Fact]
    public void Build_AMissingReadOnlyThrowawayMountPoint_ThrowsABuildSandboxExceptionNamingThePath()
    {
        using TempDirectory temp = new();
        string throwaway = temp.Combine("throwaway");
        _ = Directory.CreateDirectory(throwaway);
        string mountPoint = temp.Combine("home", ".nuget");

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => BuildSandboxArguments.Build(
                new BuildSandbox([], [], Bubblewrap, ReadOnlyThrowawayBinds: [new ThrowawayBind(throwaway, mountPoint)]),
                "/w", "dotnet", []));

        Assert.Contains(mountPoint, exception.Message, StringComparison.Ordinal);
    }

    // R2' (#1033): the warm http-cache OVERLAY is emitted inside the throwaway stage - the pair
    // `--overlay-src <cache> --tmp-overlay <cache>` (Source and Destination both name the real cache, the read-only
    // lower layer; the restore's writes go to the invisible tmpfs upper layer) - after the writable and throwaway
    // binds, before the read-only stage, so the overlay nests inside the read-only $HOME exactly like the throwaways.
    [Fact]
    public void Build_TheWarmHttpCacheOverlay_EmitsTheOverlayPairInsideTheThrowawayStage()
    {
        using TempDirectory temp = new();
        string home = temp.Combine("home");
        string cache = temp.Combine("home", ".local", "share", "NuGet", "http-cache");
        string writable = temp.Combine("run");
        string readOnly = temp.Combine("trusted");
        string throwaway = temp.Combine("throwaway");
        _ = Directory.CreateDirectory(home);
        _ = Directory.CreateDirectory(cache);
        _ = Directory.CreateDirectory(writable);
        _ = Directory.CreateDirectory(readOnly);
        _ = Directory.CreateDirectory(throwaway);
        _ = Directory.CreateDirectory(Path.Combine(home, ".dotnet"));

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([readOnly], [writable], Bubblewrap, new RestoreHome(
                home, [new ThrowawayBind(throwaway, Path.Combine(home, ".dotnet"))], HttpCacheOverlay: new ThrowawayBind(cache, cache))),
            "/work/dir", "/usr/bin/dotnet", ["build"]);

        List<string> list = [.. arguments];
        int overlay = list.IndexOf("--overlay-src");
        Assert.True(overlay > 0, "the overlay pair is missing.");
        Assert.Equal(cache, list[overlay + 1]);
        Assert.Equal("--tmp-overlay", list[overlay + 2]);
        Assert.Equal(cache, list[overlay + 3]);
        Assert.True(overlay > list.IndexOf("--bind"), "the overlay must come after the writable binds.");
        Assert.True(overlay > list.LastIndexOf("--bind"), "the overlay must come after the throwaway binds.");
        Assert.True(overlay < list.IndexOf("--ro-bind", overlay), "the overlay must come before the read-only stage.");
    }

    // A missing overlay source - the real cache gone between the plan and the start - fails closed like every missing
    // throwaway side: the pair is never dropped, or the restore would write the cache read-only, or the real tree,
    // with a cause no report names.
    [Fact]
    public void Build_AMissingHttpCacheOverlaySource_ThrowsABuildSandboxExceptionNamingThePath()
    {
        using TempDirectory temp = new();
        string home = temp.Combine("home");
        _ = Directory.CreateDirectory(home);
        string missing = temp.Combine("home", ".local", "share", "NuGet", "http-cache");

        BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
            () => BuildSandboxArguments.Build(
                new BuildSandbox([], [], Bubblewrap, new RestoreHome(home, [], HttpCacheOverlay: new ThrowawayBind(missing, missing))),
                "/w", "dotnet", []));

        Assert.Contains(missing, exception.Message, StringComparison.Ordinal);
        Assert.Contains("overlay", exception.Message, StringComparison.Ordinal);
    }

    // The number of read-only binds of the given path in the built argument list.
    private static int HomeBindCount(List<string> list, string home) => IdentityBindCount(list, "--ro-bind", home);

    // The number of `<flag> <path> <path>` triples in the built argument list.
    private static int IdentityBindCount(List<string> list, string flag, string path)
    {
        string[] triple = [flag, path, path];
        return Enumerable.Range(0, Math.Max(0, list.Count - 2))
            .Count(index => list.Skip(index).Take(3).SequenceEqual(triple, StringComparer.Ordinal));
    }

    [Fact]
    public void Build_ArgumentsStayOneEntryEach_NeverSplitOrReinterpreted()
    {
        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([], [], Bubblewrap), "/w d", "dotnet", ["a b", "--bind"]);

        Assert.Equal(["--chdir", "/w d", "--", "dotnet", "a b", "--bind"], arguments.Skip(arguments.ToList().IndexOf("--chdir")), StringComparer.Ordinal);
    }

    // #486-2, #1465: the two mounts are named members, and the list is exactly those two, in that order: /tmp and all of /run
    // (/run/user before #1465; the name stays for the refusals that name the per-user part).
    [Fact]
    public void TheTmpfsMounts_AreTheTwoNamedMountsInOrder()
    {
        Assert.Equal("/tmp", BuildSandboxArguments.TmpMount);
        Assert.Equal("/run", BuildSandboxArguments.RunMount);
        Assert.Equal("/run/user", BuildSandboxArguments.RunUserMount);
        Assert.Equal([BuildSandboxArguments.TmpMount, BuildSandboxArguments.RunMount], BuildSandboxArguments.TmpfsMounts);
    }

    [Fact]
    public void IsSupportedPlatform_MatchesOperatingSystemIsLinux()
        => Assert.Equal(OperatingSystem.IsLinux(), BuildSandboxProbe.IsSupportedPlatform);
}
