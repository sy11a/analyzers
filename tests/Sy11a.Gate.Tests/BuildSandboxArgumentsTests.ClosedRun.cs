using System.Globalization;

namespace Sy11a.Gate.Tests;

// #1465: every sandbox closes all of /run (the Docker, libvirt and system D-Bus sockets, systemd-resolved's socket - a DNS
// channel out of a sandbox with no network) with a tmpfs of its own, after the home's ancestor binds and before every bind,
// and remounts it read-only after the last bind. No plan path may lie in it, as spelled or through a link: a bind back under
// the tmpfs would reopen what it closes. The one place a plan may use is strictly under /run/user/<real uid>/. The refusal
// rows need no existing path: the check runs before every other one of the builder.
public sealed partial class BuildSandboxArgumentsTests
{
    private const string AbsentName = "sy11a-absent-1465";

    private static readonly string _uid = RealUserIdentity.UserId().ToString(CultureInfo.InvariantCulture);

    // "{uid}" is the real user id, "{other}" another one.
    private static string WithUid(string path)
    {
        string other = (RealUserIdentity.UserId() + 1).ToString(CultureInfo.InvariantCulture);
        return path.Replace("{uid}", _uid, StringComparison.Ordinal).Replace("{other}", other, StringComparison.Ordinal);
    }

    private static string ClosedRunMessage(string path)
        => $"sandbox path {path} lies under /run, which every sandbox closes (Docker, libvirt, system D-Bus sockets) (decision 0009, #1465)";

    private static string ResolvesIntoRunMessage(string path, string real)
        => $"sandbox path {path} resolves to {real}, which lies under /run, which every sandbox closes (Docker, libvirt, system D-Bus sockets) (decision 0009, #1465)";

    // The plan with `path` in the one place `shape` names; every other path lies outside /run.
    private static (BuildSandbox Sandbox, string WorkingDirectory, string Executable) WithPathAt(string shape, string path)
    {
        return shape switch
        {
            "writable" => (new BuildSandbox([], [path], Bubblewrap), "/w", "dotnet"),
            "read-only" => (new BuildSandbox([path], [], Bubblewrap), "/w", "dotnet"),
            "working directory" => (new BuildSandbox([], [], Bubblewrap), path, "dotnet"),
            "bound working directory" => (new BuildSandbox([], [path], Bubblewrap), path, "dotnet"),
            "closed root" => (new BuildSandbox([], [], Bubblewrap, ClosedRoots: [path]), "/w", "dotnet"),
            "home" => (new BuildSandbox([], [], Bubblewrap, new RestoreHome(path, [])), "/w", "dotnet"),
            "throwaway source" => (new BuildSandbox([], [], Bubblewrap, new RestoreHome("/h", [new ThrowawayBind(path, "/h/.dotnet")])), "/w", "dotnet"),
            "throwaway destination" => (new BuildSandbox([], [], Bubblewrap, new RestoreHome("/h", [new ThrowawayBind("/s", path)])), "/w", "dotnet"),
            "http-cache cover" => (new BuildSandbox([], [], Bubblewrap, new RestoreHome("/h", [], HttpCacheThrowaway: new ThrowawayBind(path, "/h/c"))), "/w", "dotnet"),
            "http-cache overlay" => (new BuildSandbox([], [], Bubblewrap, new RestoreHome("/h", [], HttpCacheOverlay: new ThrowawayBind("/s", path))), "/w", "dotnet"),
            "echo source" => (new BuildSandbox([], [], Bubblewrap, ReadOnlyThrowawayBinds: [new ThrowawayBind(path, "/e")]), "/w", "dotnet"),
            "echo destination" => (new BuildSandbox([], [], Bubblewrap, ReadOnlyThrowawayBinds: [new ThrowawayBind("/e", path)]), "/w", "dotnet"),
            "resolv.conf" => (new BuildSandbox([], [], Bubblewrap, OwnNetwork: new RestoreNetwork("/usr/bin/setpriv", "/usr/bin/unshare", "/usr/bin/pasta", path)), "/w", "dotnet"),
            "executable" => (new BuildSandbox([], [], Bubblewrap), "/w", path),
            _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, "unknown plan place"),
        };
    }

    private static BuildSandboxException RefusedAt(string shape, string path)
    {
        (BuildSandbox sandbox, string workingDirectory, string executable) = WithPathAt(shape, path);
        return Assert.Throws<BuildSandboxException>(() => BuildSandboxArguments.Build(sandbox, workingDirectory, executable, []));
    }

    [Theory]
    [InlineData("writable", "/run/docker")]
    [InlineData("read-only", "/run/docker.sock")]
    [InlineData("working directory", "/run/libvirt")]
    [InlineData("closed root", "/run/lock")]
    [InlineData("home", "/run/home")]
    [InlineData("throwaway source", "/run/systemd/x")]
    [InlineData("throwaway destination", "/run/dbus")]
    [InlineData("http-cache cover", "/run/cache")]
    [InlineData("http-cache overlay", "/run/overlay")]
    [InlineData("echo source", "/run/echo")]
    [InlineData("echo destination", "/run/echo")]
    [InlineData("resolv.conf", "/run/resolv.conf")]
    [InlineData("executable", "/run/bin/dotnet")]
    [InlineData("writable", "/run")]
    [InlineData("writable", "/run/")]
    [InlineData("writable", "/run/user")]
    [InlineData("writable", "/run/user/")]
    [InlineData("writable", "/run/user/{uid}")]
    [InlineData("writable", "/run/user/{uid}/")]
    [InlineData("writable", "/run/user/{other}/x")]
    [InlineData("writable", "/run/user/{uid}x/y")]
    [InlineData("read-only", "/run/user/{uid}/../{other}/x")]
    [InlineData("read-only", "/run//docker")]
    public void Build_APlanPathUnderTheClosedRun_IsRefused(string shape, string spelled)
    {
        string path = WithUid(spelled);

        BuildSandboxException refused = RefusedAt(shape, path);

        Assert.Equal(ClosedRunMessage(path), refused.Message);
    }

    // Strictly under the real user's runtime directory is the one part of /run a plan may name (its binds get fresh mount points
    // inside the sandbox's tmpfs); a writable path there that does not exist is skipped like any other. A working directory
    // there is one the plan binds writable (#1473: under the tmpfs over /run, an unbound one is refused, bwrap could not chdir
    // into it). A bare executable name resolves through PATH inside the sandbox, so it is no path of the plan.
    [Theory]
    [InlineData("writable", "/run/user/{uid}/x")]
    [InlineData("writable", "/run/user/{uid}/a/b")]
    [InlineData("bound working directory", "/run/user/{uid}/w")]
    [InlineData("executable", "run")]
    public void Build_APathStrictlyUnderTheUsersRuntimeDirectory_IsNotRefused(string shape, string spelled)
    {
        (BuildSandbox sandbox, string workingDirectory, string executable) = WithPathAt(shape, WithUid(spelled));

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(sandbox, workingDirectory, executable, []);

        Assert.Equal(workingDirectory, arguments[arguments.ToList().IndexOf("--chdir") + 1]);
    }

    // Through a link: a fixture link outside /run that points at /run itself is refused by its real path.
    [Fact]
    public void Build_APlanPathThatResolvesIntoTheClosedRun_IsRefusedNamingTheRealPath()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && Directory.Exists("/run"), "this host has no /run");
        using TempDirectory temp = new();
        string link = temp.Combine("run-link");
        _ = Directory.CreateSymbolicLink(link, "/run");
        string spelled = Path.Combine(link, AbsentName);
        string real = Assert.IsType<string>(PathHelper.ResolveFinal(spelled));
        Assert.StartsWith("/run/", real, StringComparison.Ordinal);

        BuildSandboxException refused = RefusedAt("read-only", spelled);

        Assert.Equal(ResolvesIntoRunMessage(spelled, real), refused.Message);
    }

    // The legacy spelling: on a host where /var/run is the link to /run, a path under it is refused by its real path.
    [Fact]
    public void Build_APlanPathUnderVarRun_IsRefusedByItsRealPathUnderRun()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && PathHelper.ResolveFinal("/var/run") is "/run", "/var/run is no link to /run on this host");

        BuildSandboxException refused = RefusedAt("writable", "/var/run/" + AbsentName);

        Assert.Equal(ResolvesIntoRunMessage("/var/run/" + AbsentName, "/run/" + AbsentName), refused.Message);
    }

    // #1465 review: a plan path whose real path cannot be resolved (here a link loop) cannot be judged against /run, so it is
    // refused, wherever the plan names it.
    [Theory]
    [InlineData("writable")]
    [InlineData("read-only")]
    [InlineData("working directory")]
    [InlineData("throwaway source")]
    [InlineData("executable")]
    public void Build_APlanPathThatIsALinkLoop_IsRefusedAsUnresolvable(string shape)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the link walk is Linux's");
        using TempDirectory temp = new();
        string loop = temp.Combine("loop-a");
        _ = File.CreateSymbolicLink(loop, temp.Combine("loop-b"));
        _ = File.CreateSymbolicLink(temp.Combine("loop-b"), loop);
        Assert.Null(PathHelper.ResolveFinal(loop));

        BuildSandboxException refused = RefusedAt(shape, loop);

        Assert.Equal(
            $"sandbox path {loop} cannot be resolved to a real path ({PathHelper.UnresolvableReason}); the gate cannot tell whether it lies under the closed /run (decision 0009, #1465)",
            refused.Message);
    }

    // The control: a writable path that does not exist yet resolves (through its existing ancestors) and is not refused; the
    // builder skips its bind, as for any missing writable path.
    [Fact]
    public void Build_AWritablePathThatDoesNotExistYet_IsNotRefused()
    {
        using TempDirectory temp = new();
        string missing = temp.Combine("not-yet", "deeper");

        List<string> list = [.. BuildSandboxArguments.Build(new BuildSandbox([], [missing], Bubblewrap), "/w", "dotnet", [])];

        Assert.DoesNotContain(missing, list, StringComparer.Ordinal);
        Assert.Equal("/w", list[list.IndexOf("--chdir") + 1]);
    }

    // The order: `--tmpfs /run` (never the old `--tmpfs /run/user`) after the ancestor binds of the home and before every
    // --bind and --ro-bind; the closed root's tmpfs after the read-only $HOME (#1473: a tmpfs before it is covered by it) and
    // before every other bind; `--remount-ro /run` after the last bind (the restore's resolv.conf) and right before the
    // environment flags (a closed root outside $HOME is not remounted).
    [Fact]
    public void Build_TheClosedRun_IsMountedBeforeEveryBindAndRemountedReadOnlyAfterTheLast()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && Directory.Exists("/run"), "this host has no /run");
        using TempDirectory temp = new();
        (_, string home) = RealHomeTree(temp);
        string writable = Directory.CreateDirectory(temp.Combine("rw")).FullName;
        string readOnly = Directory.CreateDirectory(temp.Combine("ro")).FullName;
        string closed = Directory.CreateDirectory(temp.Combine("closed")).FullName;
        BuildSandbox sandbox = new(
            [readOnly], [writable], Bubblewrap, new RestoreHome(home, []), ClosedRoots: [closed],
            OwnNetwork: RestoreNetwork.Prepare(_networkPrograms, writable));

        List<string> list = [.. BuildSandboxArguments.Build(sandbox, "/w", "dotnet", ["restore"])];

        int afterAncestors = AssertAncestorBlockAfterTheSeed(list, home);
        int tmpfs = Enumerable.Range(0, list.Count - 1).Single(index => list[index] is "--tmpfs" && list[index + 1] is "/run");
        Assert.DoesNotContain(Enumerable.Range(0, list.Count - 1), index => list[index] is "--tmpfs" && list[index + 1] is "/run/user");
        int[] binds = [.. Enumerable.Range(0, list.Count).Where(index => list[index] is "--bind" or "--ro-bind")];
        Assert.NotEmpty(binds);
        Assert.True(tmpfs > afterAncestors && tmpfs < binds.Min(), "the /run tmpfs is not between the ancestor binds and the first bind.");
        int closedTmpfs = Enumerable.Range(0, list.Count - 1).Single(index => list[index] is "--tmpfs" && list[index + 1] == closed);
        Assert.Equal(["--ro-bind", home, home], list.GetRange(binds.Min(), 3));
        int firstOtherBind = binds.Where(index => index > binds.Min()).Min();
        Assert.True(binds.Min() < closedTmpfs && closedTmpfs < firstOtherBind, "the closed root's tmpfs is not between the read-only $HOME and the next bind.");
        int remount = list.IndexOf("--remount-ro");
        Assert.Equal(["--remount-ro", "/run", "--setenv"], list.GetRange(remount, 3));
        Assert.Equal(binds.Max() + 3, remount);
        Assert.Equal(BuildSandboxArguments.ResolvConfDestination(), list[remount - 1]);
        Assert.Equal(1, list.Count(argument => argument is "--remount-ro"));
    }
}
