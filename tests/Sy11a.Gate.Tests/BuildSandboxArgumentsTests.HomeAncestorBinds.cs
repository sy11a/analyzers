namespace Sy11a.Gate.Tests;

// #1456: every real folder above the restore's $HOME (excluding /) is mounted on itself, top-down, as one block right after the
// --dev-bind / / seed and before --proc, so before every tmpfs (the closed run roots included). A mount point cannot be renamed
// away (EBUSY), so the sandboxed code cannot move a folder above $HOME and plant another $HOME for the next run. The binds name
// the real folders, never a linked spelling. No home (the probe) binds nothing; a missing home fails closed with the read-only
// bind's own words; a home whose real path cannot be resolved fails closed with its own words.
public sealed partial class BuildSandboxArgumentsTests
{
    private static readonly string _deepSegment = new('d', 250);

    // `folder` followed by ten 250-byte folder names: about 2.5 KB, so two of them in one real path exceed PATH_MAX (4096).
    private static string DeepUnder(string folder) => Path.Combine([folder, .. Enumerable.Repeat(_deepSegment, 10)]);

    // `--dev-bind A A` for each folder above `realHome` other than /, top-down.
    private static string[] AncestorBlock(string realHome)
    {
        List<string> block = [];
        for (string? folder = Path.GetDirectoryName(realHome); !string.IsNullOrEmpty(folder) && folder is not "/"; folder = Path.GetDirectoryName(folder))
        {
            block.InsertRange(0, ["--dev-bind", folder, folder]);
        }

        return [.. block];
    }

    // The block of `realHome`'s ancestors sits right after the --dev-bind / / seed, followed by the /dev/shm and /dev/mqueue
    // mounts (#1474, DeviceIpc: after the ancestor binds, so no bind of a folder above $HOME covers them) and --proc; answers the
    // index right after the ancestor block (the first device mount, or --proc).
    private static int AssertAncestorBlockAfterTheSeed(List<string> list, string realHome)
    {
        int seed = Enumerable.Range(0, list.Count - 2).First(index => list[index] is "--dev-bind" && list[index + 1] is "/" && list[index + 2] is "/") + 3;
        string[] block = AncestorBlock(realHome);
        Assert.True(block.Length >= 9, "the fixture home lies fewer than three folders below /: " + realHome);
        Assert.Equal([.. block, .. DeviceIpc(), "--proc"], list.Skip(seed).Take(block.Length + DeviceIpc().Length + 1), StringComparer.Ordinal);
        return seed + block.Length;
    }

    // The message of the BuildSandboxException a sandbox with the plain RestoreHome `home` (and `closedRoots`, when given) is
    // refused with; the row fails when the builder does not refuse it.
    private static string RefusalWithHome(string home, IReadOnlyList<string>? closedRoots = null)
        => Refusal(new BuildSandbox([], [], Bubblewrap, new RestoreHome(home, []), ClosedRoots: closedRoots));

    // The message of the BuildSandboxException `sandbox` is refused with; the row fails when the builder does not refuse it.
    private static string Refusal(BuildSandbox sandbox)
        => Assert.Throws<BuildSandboxException>(() => BuildSandboxArguments.Build(sandbox, "/w", "dotnet", [])).Message;

    // A real fixture root (the temp folder resolved through its links) holding <root>/g/p/home.
    private static (string Root, string Home) RealHomeTree(TempDirectory temp)
    {
        string root = PathHelper.ResolveFinal(temp.Path) ?? throw new InvalidOperationException("the temp folder does not resolve");
        string home = Directory.CreateDirectory(Path.Combine(root, "g", "p", "home")).FullName;
        return (root, home);
    }

    [Fact]
    public void Build_ARestoreHome_MountsEveryFolderAboveItOnItselfTopDownRightAfterTheSeed()
    {
        using TempDirectory temp = new();
        (_, string home) = RealHomeTree(temp);

        List<string> list = [.. BuildSandboxArguments.Build(new BuildSandbox([], [], Bubblewrap, new RestoreHome(home, [])), "/w", "dotnet", [])];

        _ = AssertAncestorBlockAfterTheSeed(list, home);
    }

    // A closed run root under the home's grandparent: its tmpfs, like /tmp's and /run's, comes after every ancestor bind -
    // a bind after a tmpfs would mount the host's folder back over it.
    [Fact]
    public void Build_AClosedRootUnderTheHomesGrandparent_EveryAncestorBindPrecedesEveryTmpfs()
    {
        using TempDirectory temp = new();
        (string root, string home) = RealHomeTree(temp);
        string closed = Directory.CreateDirectory(Path.Combine(root, "g", "closed")).FullName;

        BuildSandbox sandbox = new([], [], Bubblewrap, new RestoreHome(home, []), ClosedRoots: [closed]);

        List<string> list = [.. BuildSandboxArguments.Build(sandbox, "/w", "dotnet", [])];

        int afterBlock = AssertAncestorBlockAfterTheSeed(list, home);
        List<int> tmpfs = [.. Enumerable.Range(0, list.Count).Where(index => list[index] is "--tmpfs")];
        Assert.Contains(tmpfs, index => list[index + 1] == closed);
        Assert.NotEmpty(tmpfs);
        Assert.All(tmpfs, index => Assert.True(index >= afterBlock, "a tmpfs comes before an ancestor bind: " + list[index + 1]));
    }

    // <root>/lnk -> <root>/r/g, the home spelled <root>/lnk/p/home: the binds name <root>/r/g/p's real folders, and no
    // --dev-bind names the link's spelling.
    [Fact]
    public void Build_AHomeSpelledThroughALink_MountsTheFoldersAboveItsRealPath()
    {
        using TempDirectory temp = new();
        string root = PathHelper.ResolveFinal(temp.Path) ?? throw new InvalidOperationException("the temp folder does not resolve");
        string real = Directory.CreateDirectory(Path.Combine(root, "r", "g", "p", "home")).FullName;
        string link = Path.Combine(root, "lnk");
        _ = Directory.CreateSymbolicLink(link, Path.Combine(root, "r", "g"));
        string spelled = Path.Combine(link, "p", "home");

        List<string> list = [.. BuildSandboxArguments.Build(new BuildSandbox([], [], Bubblewrap, new RestoreHome(spelled, [])), "/w", "dotnet", [])];

        _ = AssertAncestorBlockAfterTheSeed(list, real);
        List<int> devBinds = [.. Enumerable.Range(0, list.Count - 2).Where(index => list[index] is "--dev-bind")];
        Assert.NotEmpty(devBinds);
        Assert.All(devBinds, index => Assert.False(
            list[index + 1].StartsWith(link, StringComparison.Ordinal) || list[index + 2].StartsWith(link, StringComparison.Ordinal),
            "a --dev-bind names the link's spelling: " + list[index + 1]));
    }

    // The control: no RestoreHome (the probe) adds no ancestor bind; the seed and its /dev/shm and /dev/mqueue mounts (#1474) are
    // followed by --proc as before #1456.
    [Fact]
    public void Build_NoRestoreHome_AddsNoAncestorBinds()
    {
        List<string> list = [.. BuildSandboxArguments.Build(new BuildSandbox([], [], Bubblewrap), "/w", "dotnet", [])];

        Assert.Equal(1, list.Count(argument => argument is "--dev-bind"));
        Assert.Equal([.. DeviceIpc(), "--proc"], list.Skip(list.IndexOf("--dev-bind") + 3).Take(DeviceIpc().Length + 1), StringComparer.Ordinal);
    }

    // The control: a home that does not exist fails closed with RestoreHome.MissingHomeMessage, in full.
    [Fact]
    public void Build_AMissingRestoreHomeUnderTheTree_ThrowsTheMissingHomeMessage()
    {
        using TempDirectory temp = new();
        (string root, _) = RealHomeTree(temp);
        string missing = Path.Combine(root, "g", "p", "gone");

        Assert.Equal(RestoreHome.MissingHomeMessage(missing), RefusalWithHome(missing));
    }

    // <root>/j -> <root>/a/<10 x 250-byte folders>, the home spelled <root>/j/<10 x 250-byte folders>/home: it exists (the kernel
    // opens the short spelling), but its real path is longer than PATH_MAX, so PathHelper.ResolveFinal answers null and the
    // sandbox would not know which folders to keep in place: refused, in full. Since the #1465 review the closed-/run check,
    // which runs before the ancestor binds, refuses it first: it cannot tell whether the home lies under /run either.
    [Fact]
    public void Build_ARestoreHomeWhoseRealPathCannotBeResolved_IsRefused()
    {
        using TempDirectory temp = new();
        string root = PathHelper.ResolveFinal(temp.Path) ?? throw new InvalidOperationException("the temp folder does not resolve");
        string first = Directory.CreateDirectory(DeepUnder(Path.Combine(root, "a"))).FullName;
        string link = Path.Combine(root, "j");
        _ = Directory.CreateSymbolicLink(link, first);
        string home = Directory.CreateDirectory(Path.Combine(DeepUnder(link), "home")).FullName;
        try
        {
            Assert.True(Directory.Exists(home), "the kernel does not open the short spelling: " + home);
            Assert.Null(PathHelper.ResolveFinal(home));

            Assert.Equal(
                $"sandbox path {home} cannot be resolved to a real path ({PathHelper.UnresolvableReason}); the gate cannot tell whether it lies under the closed /run (decision 0009, #1465)",
                RefusalWithHome(home));
        }
        finally
        {
            // Removed through the short spelling: the real path is too long to remove by its own.
            Directory.Delete(Path.Combine(link, _deepSegment), recursive: true);
        }
    }
}
