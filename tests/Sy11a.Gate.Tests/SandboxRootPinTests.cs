using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

// #1417: the pin of one root of the gate's run tree (SandboxRootPin) - its device and inode, links followed, taken by the plan
// and compared around every sandbox - and the argument builder's tmpfs over a closed run temp root (BuildSandbox.ClosedRoots).
// A root that is missing, not a directory, or another directory at the same spelling is refused as a BuildSandboxException
// naming the root and the moment; never a pass. Fixture directories only; Linux only (the stat read and the bwrap argument
// order are Linux's).
public sealed class SandboxRootPinTests : IDisposable
{
    private const string Bubblewrap = "/usr/bin/bwrap";

    private const string What = "the run's temp root";

    private const string Remedy = "set TMPDIR elsewhere";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Take_ADirectory_RecordsItsDeviceAndInode()
    {
        RequireLinux();
        string root = Directory.CreateDirectory(_temp.Combine("parent", "root")).FullName;

        SandboxRootPin pin = SandboxRootPin.Take(root, What, Remedy);

        (uint _, ulong device, ulong inode) = Assert.NotNull(UnixStat.TryStatIdentity(root));
        Assert.Equal((root, What, Remedy, device, inode), (pin.Path, pin.What, pin.Remedy, pin.Device, pin.Inode));
    }

    // Links followed, the way bwrap resolves a bind's source: a link to the directory pins the directory.
    [Fact]
    public void Take_ALinkToADirectory_PinsTheDirectoryItLeadsTo()
    {
        RequireLinux();
        string root = Directory.CreateDirectory(_temp.Combine("real")).FullName;
        string link = Directory.CreateSymbolicLink(_temp.Combine("link"), root).FullName;

        SandboxRootPin byLink = SandboxRootPin.Take(link, What, Remedy);
        SandboxRootPin byPath = SandboxRootPin.Take(root, What, Remedy);

        Assert.Equal((byPath.Device, byPath.Inode), (byLink.Device, byLink.Inode));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Take_AMissingRootOrAFile_IsRefusedNamingTheRootAndTheRemedy(bool file)
    {
        RequireLinux();
        string root = file ? _temp.WriteFile("root", "x") : _temp.Combine("missing");

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => SandboxRootPin.Take(root, What, Remedy));

        AssertMentions(refused, $"{What} {root} is not a directory the gate can pin", Remedy, "#1417");
    }

    // A null or empty list is the plan without a run tree (the probe, the arch tool's plans): nothing compared.
    [Fact]
    public void RequireUnchanged_NoPins_ComparesNothing()
    {
        SandboxRootPin.RequireUnchanged(pins: null, SandboxRootPin.BeforeStart);
        SandboxRootPin.RequireUnchanged([], SandboxRootPin.AfterExit);
    }

    [Fact]
    public void RequireUnchanged_TheSameDirectories_Passes()
    {
        RequireLinux();
        string first = Directory.CreateDirectory(_temp.Combine("a")).FullName;
        string second = Directory.CreateDirectory(_temp.Combine("b")).FullName;
        SandboxRootPin[] pins = [SandboxRootPin.Take(first, What, Remedy), SandboxRootPin.Take(second, "the packages root", Remedy)];
        File.WriteAllText(Path.Combine(first, "written-by-the-build"), "x");

        SandboxRootPin.RequireUnchanged(pins, SandboxRootPin.BeforeStart);
        SandboxRootPin.RequireUnchanged(pins, SandboxRootPin.AfterExit);
    }

    // The replant: the parent of the root is moved away (the mount moves with it) and another tree is planted at the spelling.
    // The planted root is a real directory of the same spelling, so only its identity tells it apart.
    [Theory]
    [InlineData(SandboxRootPin.BeforeStart)]
    [InlineData(SandboxRootPin.AfterExit)]
    public void RequireUnchanged_ARootReplantedAfterItsParentWasMoved_IsRefusedNamingTheMoment(string moment)
    {
        RequireLinux();
        string parent = Directory.CreateDirectory(_temp.Combine("parent")).FullName;
        string root = Directory.CreateDirectory(Path.Combine(parent, "root")).FullName;
        SandboxRootPin pin = SandboxRootPin.Take(root, What, Remedy);
        Directory.Move(parent, _temp.Combine("parent-away"));
        _ = Directory.CreateDirectory(root);

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => SandboxRootPin.RequireUnchanged([pin], moment));

        AssertMentions(refused, $"{What} {root} is no longer the directory the plan pinned ({moment})", "nothing of it is read or bound", Remedy, "#1417");
    }

    // The second pin of the list is checked too: the first is unchanged, the second is gone.
    [Fact]
    public void RequireUnchanged_ARemovedSecondRoot_IsRefusedNamingIt()
    {
        RequireLinux();
        string kept = Directory.CreateDirectory(_temp.Combine("kept")).FullName;
        string removed = Directory.CreateDirectory(_temp.Combine("removed")).FullName;
        SandboxRootPin[] pins = [SandboxRootPin.Take(kept, What, Remedy), SandboxRootPin.Take(removed, "the packages root", Remedy)];
        Directory.Delete(removed);

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => SandboxRootPin.RequireUnchanged(pins, SandboxRootPin.AfterExit));

        AssertMentions(refused, $"the packages root {removed} is no longer the directory the plan pinned (after the sandbox ended)");
    }

    // A file planted at the spelling is not the pinned directory either.
    [Fact]
    public void RequireUnchanged_AFileAtTheRootsSpelling_IsRefused()
    {
        RequireLinux();
        string root = Directory.CreateDirectory(_temp.Combine("root")).FullName;
        SandboxRootPin pin = SandboxRootPin.Take(root, What, Remedy);
        Directory.Delete(root);
        File.WriteAllText(root, "planted");

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => SandboxRootPin.RequireUnchanged([pin], SandboxRootPin.BeforeStart));

        AssertMentions(refused, $"{What} {root} is no longer the directory the plan pinned (before the sandbox starts)");
    }

    // #1417 (the review's m2): the pin check runs before the argument builder reads the file system. A pinned closed root
    // moved away (its parent renamed, nothing planted back) is the pin's refusal before the sandbox starts - not the argument
    // builder's missing-mount-point message - and the sandbox program is never started.
    [Fact]
    public async Task RunAsync_APinnedClosedRootMovedAway_IsThePinsRefusalBeforeTheArgumentBuilderAsync()
    {
        RequireLinux();
        string parent = Directory.CreateDirectory(_temp.Combine("var-tmp")).FullName;
        string root = Directory.CreateDirectory(Path.Combine(parent, "run-root")).FullName;
        string ran = _temp.Combine("bwrap-ran");
        string bubblewrap = _temp.WriteFile("stand-in-bwrap", $"#!/bin/sh\necho ran > '{ran}'\n");
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(bubblewrap, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        BuildSandbox sandbox = new([], [], bubblewrap, ClosedRoots: [root], PinnedRoots: [SandboxRootPin.Take(root, What, Remedy)]);
        Directory.Move(parent, _temp.Combine("var-tmp-away"));

        BuildSandboxException refused = await Assert.ThrowsAsync<BuildSandboxException>(async () =>
            await BuildProcess.RunAsync("/bin/sh", ["-c", "exit 0"], _temp.Path, environment: null, sandbox, TestContext.Current.CancellationToken));

        AssertMentions(refused, $"{What} {root} is no longer the directory the plan pinned ({SandboxRootPin.BeforeStart})", Remedy, "#1417");
        Assert.DoesNotContain("does not exist", refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(ran), "the sandbox program ran over a moved run temp root.");
    }

    // The closed run temp root's tmpfs sits after the other tmpfs and, since #1473, after the read-only $HOME (a tmpfs before
    // that bind is covered by it), and before every other bind: a writable bind under it comes after it, so the run directory is
    // mounted back over the closed root.
    [Fact]
    public void Build_AClosedRoot_GetsATmpfsAfterTheOtherTmpfsAndBeforeTheBinds()
    {
        RequireLinux();
        string root = Directory.CreateDirectory(_temp.Combine("var-tmp", "run-root")).FullName;
        string runDirectory = Directory.CreateDirectory(Path.Combine(root, "build")).FullName;
        string home = Directory.CreateDirectory(_temp.Combine("home")).FullName;

        IReadOnlyList<string> arguments = BuildSandboxArguments.Build(
            new BuildSandbox([], [runDirectory], Bubblewrap, new RestoreHome(home, []), ClosedRoots: [root]),
            runDirectory,
            "/usr/bin/dotnet",
            ["build"]);
        List<string> list = [.. arguments];

        int closed = IndexOfPair(list, "--tmpfs", root);
        Assert.True(closed > IndexOfPair(list, "--tmpfs", "/tmp"), "the closed root's tmpfs must come after the /tmp tmpfs.");
        if (Directory.Exists("/run"))
        {
            Assert.True(closed > IndexOfPair(list, "--tmpfs", "/run"), "the closed root's tmpfs must come after the /run tmpfs.");
        }

        Assert.True(closed > IndexOfPair(list, "--ro-bind", home), "the closed root's tmpfs must come after the read-only $HOME.");
        Assert.True(closed < IndexOfPair(list, "--bind", runDirectory), "the closed root's tmpfs must come before the run directory's bind.");
    }

    // A missing closed root is refused: bwrap would create its mount point through the writable host root. The working
    // directory lies outside every closed mount, so only the root decides (#1473 refuses an unbound one under /tmp).
    [Fact]
    public void Build_AMissingClosedRoot_IsRefusedNamingIt()
    {
        RequireLinux();
        string missing = _temp.Combine("gone");

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => BuildSandboxArguments.Build(
            new BuildSandbox([], [], Bubblewrap, ClosedRoots: [missing]), "/w", "/usr/bin/dotnet", ["build"]));

        AssertMentions(refused, $"sandbox closed run temp root does not exist: {missing}", "#1417");
    }

    // No closed roots (null or empty): no tmpfs beyond /dev/shm (#1474), /tmp and /run (/run/user before #1465); /dev/shm and
    // /run only where the host has them.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Build_NoClosedRoots_AddsNoTmpfs(bool empty)
    {
        IReadOnlyList<string> list = BuildSandboxArguments.Build(
            new BuildSandbox([], [], Bubblewrap, ClosedRoots: empty ? [] : null), "/w", "/usr/bin/dotnet", ["build"]);

        List<string> tmpfs = [.. Enumerable.Range(0, list.Count - 1).Where(index => list[index] is "--tmpfs").Select(index => list[index + 1])];
        string[] mounts = ["/dev/shm", .. BuildSandboxArguments.TmpfsMounts];
        Assert.Equal(mounts.Where(mount => mount is "/tmp" || Directory.Exists(mount)), tmpfs, StringComparer.Ordinal);
    }

    private static int IndexOfPair(List<string> list, string flag, string path)
    {
        for (int index = 0; index + 1 < list.Count; index++)
        {
            if (list[index] == flag && list[index + 1] == path)
            {
                return index;
            }
        }

        Assert.Fail($"no `{flag} {path}` in the argument list: {string.Join(' ', list)}");
        return -1;
    }

    private static void AssertMentions(BuildSandboxException exception, params string[] parts)
    {
        foreach (string part in parts)
        {
            Assert.Contains(part, exception.Message, StringComparison.Ordinal);
        }
    }

    private static void RequireLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the sandbox's stat read and argument order are Linux only");
}
