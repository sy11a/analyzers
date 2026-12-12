namespace Sy11a.Gate.Tests;

// #1473: the read-only $HOME bind stops writes, not connect() to a Unix socket or open() of a FIFO under it - the .NET
// diagnostics sockets and debugger FIFOs of the host's builds in a TMPDIR under ~/.cache, the ssh and gpg agents' sockets. So a
// sandbox with a home closes ~/.cache, ~/.ssh and ~/.gnupg (each that exists, by its real path) with a tmpfs of its own right
// after the read-only $HOME and before every other bind, closes a run root under $HOME after them, and remounts all of them
// read-only after the last bind. A home folder that is a link out of $HOME, or that cannot be resolved, and a closed root
// that is or contains $HOME, are refused (SY-SANDBOX). Every sandbox sets DOTNET_EnableDiagnostics=0. On the base commit
// (8147d6a44) every row here fails: no home tmpfs, no refusal, no environment flag.
public sealed partial class BuildSandboxArgumentsTests
{
    private static readonly string[] _homeFolders = [".cache", ".ssh", ".gnupg"];

    // The fixture home <root>/g/p/home with each of `folders` made under it; answers the home.
    private static string HomeWith(TempDirectory temp, params string[] folders)
    {
        (_, string home) = RealHomeTree(temp);
        foreach (string folder in folders)
        {
            _ = Directory.CreateDirectory(Path.Combine(home, folder));
        }

        return home;
    }

    // `flag path` for each of `paths`, in order.
    private static string[] Pairs(string flag, IEnumerable<string> paths)
    {
        List<string> pairs = [];
        foreach (string path in paths)
        {
            pairs.Add(flag);
            pairs.Add(path);
        }

        return [.. pairs];
    }

    // The whole list of a sandbox with a home holding all three folders, a closed root under the home holding the writable run
    // directory, and a read-only root outside it: the home tmpfs after the read-only $HOME, the closed root's after them, the
    // binds, then every one of them remounted read-only after the last bind, in the same order.
    [Fact]
    public void Build_AHomeWithItsFoldersAndAClosedRootUnderIt_PinsTheExactSequence()
    {
        using TempDirectory temp = new();
        string home = HomeWith(temp, [.. _homeFolders, "t"]);
        string closed = Path.Combine(home, "t");
        string run = Directory.CreateDirectory(Path.Combine(closed, "run")).FullName;
        string readOnly = Directory.CreateDirectory(temp.Combine("trusted")).FullName;
        string[] folders = [.. _homeFolders.Select(folder => Path.Combine(home, folder))];

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([readOnly], [run], Bubblewrap, new RestoreHome(home, []), ClosedRoots: [closed]), "/w", "/usr/bin/dotnet", ["build"]);

        string[] expected =
        [
            "--unshare-pid", "--unshare-ipc", "--unshare-net", "--new-session", "--die-with-parent",
            "--dev-bind", "/", "/",
            .. AncestorBlock(home),
            .. DeviceIpc(),
            "--proc", "/proc",
            "--tmpfs", "/tmp",
            .. RunTmpfs(),
            "--ro-bind", home, home,
            .. Pairs("--tmpfs", folders),
            "--tmpfs", closed,
            "--bind", run, run,
            "--ro-bind", readOnly, readOnly,
            .. RunRemount(),
            .. Pairs("--remount-ro", folders),
            "--remount-ro", closed,
            "--setenv", "TMPDIR", "/tmp",
            "--setenv", "DOTNET_EnableDiagnostics", "0",
            "--setenv", "XDG_RUNTIME_DIR", "/tmp",
            "--chdir", "/w",
            "--",
            "/usr/bin/dotnet", "build",
        ];
        Assert.Equal(expected, arguments, StringComparer.Ordinal);
    }

    // A restore: the home tmpfs sit right after `--ro-bind $HOME`, before the first --bind; their remounts come after the last
    // bind, the resolv.conf over /etc/resolv.conf, and after /run's remount, right before the environment flags.
    [Fact]
    public void Build_TheHomeTmpfs_FollowTheReadOnlyHomeAndAreRemountedAfterTheResolvConfBind()
    {
        using TempDirectory temp = new();
        string home = HomeWith(temp, _homeFolders);
        string writable = Directory.CreateDirectory(temp.Combine("rw")).FullName;
        string[] folders = [.. _homeFolders.Select(folder => Path.Combine(home, folder))];
        BuildSandbox sandbox = new(
            [], [writable], Bubblewrap, new RestoreHome(home, []), OwnNetwork: RestoreNetwork.Prepare(_networkPrograms, writable));

        List<string> list = [.. BuildSandboxArguments.Build(sandbox, "/w", "dotnet", ["restore"])];

        int homeBind = Enumerable.Range(0, list.Count - 2).Single(index => list[index] is "--ro-bind" && list[index + 1] == home);
        Assert.Equal(Pairs("--tmpfs", folders), list.GetRange(homeBind + 3, 6), StringComparer.Ordinal);
        Assert.Equal(["--bind", writable, writable], list.GetRange(homeBind + 9, 3));
        int resolvConf = list.IndexOf(BuildSandboxArguments.ResolvConfDestination());
        Assert.Equal("--ro-bind", list[resolvConf - 2]);
        string[] tail = [.. RunRemount(), .. Pairs("--remount-ro", folders), "--setenv"];
        Assert.Equal(tail, list.GetRange(resolvConf + 1, tail.Length), StringComparer.Ordinal);
    }

    // Only a folder that exists gets a tmpfs (and its remount): a missing ~/.cache and a FILE named .gnupg get none.
    [Fact]
    public void Build_OnlyTheHomeFoldersThatExist_GetATmpfs()
    {
        using TempDirectory temp = new();
        string home = HomeWith(temp, ".ssh");
        File.WriteAllText(Path.Combine(home, ".gnupg"), "a file");

        List<string> list = [.. BuildSandboxArguments.Build(new BuildSandbox([], [], Bubblewrap, new RestoreHome(home, [])), "/w", "dotnet", [])];

        string ssh = Path.Combine(home, ".ssh");
        Assert.Equal([ssh], HomeMounts(list, "--tmpfs", home), StringComparer.Ordinal);
        Assert.Equal([ssh], HomeMounts(list, "--remount-ro", home), StringComparer.Ordinal);
    }

    // A home folder linked to another folder under $HOME is closed by its real path, never by the link's spelling.
    [Fact]
    public void Build_AHomeFolderLinkedInsideTheHome_GetsATmpfsAtItsRealPath()
    {
        using TempDirectory temp = new();
        string home = HomeWith(temp, "real-cache");
        string real = Path.Combine(home, "real-cache");
        _ = Directory.CreateSymbolicLink(Path.Combine(home, ".cache"), real);

        AssertClosedAndRemountedUnder(new BuildSandbox([], [], Bubblewrap, new RestoreHome(home, [])), real, home);
    }

    // `sandbox`'s arguments close exactly `mount` among the mounts under `under`: one tmpfs, one read-only remount.
    private static void AssertClosedAndRemountedUnder(BuildSandbox sandbox, string mount, string under)
    {
        List<string> list = [.. BuildSandboxArguments.Build(sandbox, "/w", "dotnet", [])];

        Assert.Equal([mount], HomeMounts(list, "--tmpfs", under), StringComparer.Ordinal);
        Assert.Equal([mount], HomeMounts(list, "--remount-ro", under), StringComparer.Ordinal);
    }

    // A home folder that is a link out of $HOME (or to $HOME itself): a tmpfs there would hide a folder the gate does not own,
    // so the sandbox is refused, in full.
    [Theory]
    [InlineData(".cache", "outside")]
    [InlineData(".ssh", "outside")]
    [InlineData(".gnupg", "outside")]
    [InlineData(".cache", "the home")]
    public void Build_AHomeFolderThatIsALinkOutOfTheHome_IsRefused(string folder, string target)
    {
        using TempDirectory temp = new();
        string home = HomeWith(temp);
        string real = target is "outside" ? Directory.CreateDirectory(temp.Combine("outside")).FullName : home;
        string spelled = Path.Combine(home, folder);
        _ = Directory.CreateSymbolicLink(spelled, real);

        Assert.Equal(
            $"$HOME/{folder} ({spelled}) resolves to {real}, which is not a folder under $HOME ({home}); the sandbox closes it with a tmpfs and does not mount one over a folder outside $HOME; make {spelled} a real folder under $HOME (decision 0009, #1473)",
            RefusalWithHome(home));
    }

    // A home folder that cannot be resolved (a link to itself, ELOOP) cannot be closed: refused, in full.
    [Fact]
    public void Build_AHomeFolderThatCannotBeResolved_IsRefused()
    {
        using TempDirectory temp = new();
        string home = HomeWith(temp);
        string ssh = File.CreateSymbolicLink(Path.Combine(home, ".ssh"), Path.Combine(home, ".ssh")).FullName;
        Assert.Null(PathHelper.ResolveFinal(ssh));

        string refusal = RefusalWithHome(home);

        Assert.Equal(
            $"$HOME/.ssh ({ssh}) cannot be resolved to a real path ({PathHelper.UnresolvableReason}); the sandbox closes it with a tmpfs and cannot close a folder it cannot resolve (decision 0009, #1473)",
            refusal);
    }

    // A closed root that is $HOME or contains it - as spelled or through a link - would hide the read-only $HOME: refused.
    [Theory]
    [InlineData("the home")]
    [InlineData("its parent")]
    [InlineData("a link to its parent")]
    public void Build_AClosedRootThatIsOrContainsTheHome_IsRefused(string shape)
    {
        using TempDirectory temp = new();
        string home = HomeWith(temp);
        string parent = Path.GetDirectoryName(home)!;
        string root = shape switch
        {
            "the home" => home,
            "its parent" => parent,
            _ => Directory.CreateSymbolicLink(temp.Combine("parent-link"), parent).FullName,
        };

        Assert.Equal(
            $"sandbox closed run temp root {root} is $HOME ({home}) or contains it; its tmpfs would hide the read-only $HOME (decision 0009, #1473)",
            RefusalWithHome(home, [root]));
    }

    // Every sandbox shape - the probe (no home), a build with a home, a restore with its own network - sets
    // DOTNET_EnableDiagnostics=0, once, inside the environment block.
    [Theory]
    [InlineData("probe")]
    [InlineData("home")]
    [InlineData("own network")]
    public void Build_EverySandboxShape_SetsDotnetEnableDiagnosticsToZero(string shape)
    {
        using TempDirectory temp = new();
        string home = HomeWith(temp);
        BuildSandbox sandbox = shape switch
        {
            "probe" => new BuildSandbox([], [], Bubblewrap),
            "home" => new BuildSandbox([], [], Bubblewrap, new RestoreHome(home, [])),
            _ => new BuildSandbox([], [], Bubblewrap, new RestoreHome(home, []), OwnNetwork: RestoreNetwork.Prepare(_networkPrograms, temp.Path)),
        };

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(sandbox, "/w", "dotnet", []);

        SandboxArgumentExpectations.AssertDiagnosticsOff(arguments);
    }

    // The destinations of every `flag` pair that lie under `home`, in order.
    private static List<string> HomeMounts(List<string> list, string flag, string home)
        => [.. Enumerable.Range(0, list.Count - 1).Where(index => list[index] == flag && list[index + 1].StartsWith(home + "/", StringComparison.Ordinal)).Select(index => list[index + 1])];
}
