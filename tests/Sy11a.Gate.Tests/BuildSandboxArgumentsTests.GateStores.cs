namespace Sy11a.Gate.Tests;

// #1506 (the Opus final review's MAJOR): the gate stores (BuildSandbox.GateStores, the stores whose sy11a.* folders the plan
// binds read-only) are kept in place, as the folders above $HOME are (#1456): rename(2) of an ancestor of a read-only mount is
// allowed, so code that can write above a store could move it away and plant another at its spelling. Stage A
// (GateStoreAncestorBinds): a store outside the restore's real $HOME gets `--dev-bind F F` for itself and each folder from the
// first below / down to it, top-down, right after the HomeAncestorBinds block and before the /dev/shm and /dev/mqueue mounts,
// skipping the folders that block mounts and the home itself; a store under the home gets none. Stage B
// (GateStoreWritableRootBinds): a store strictly inside a writable root gets the folders from that root's child down to it,
// right after the last writable --bind and before the read-only binds; a folder that is a writable root mounted by the
// writable binds (not the covered working directory, not a root a later bind covers) is skipped, one that contains an
// earlier mount is refused. A store that is not a directory at its own spelling is refused. HomeAncestorBinds'
// own output is pinned unchanged by the #1456 rows (BuildSandboxArgumentsTests.HomeAncestorBinds.cs). Vacuity: every row fails
// on the commit before "#1506 review MAJOR", where BuildSandbox has no GateStores member (compile level); behaviourally the bind
// and refusal rows fail there too (no store bind, no refusal), and the under-$HOME row would pass (a guard).
public sealed partial class BuildSandboxArgumentsTests
{
    // The folder `parts` names under `parent`, created; its full path.
    private static string MadeUnder(string parent, params string[] parts) => Directory.CreateDirectory(Path.Combine([parent, .. parts])).FullName;

    // `--dev-bind F F` for each of `folders`, in order.
    private static string[] IdentityDevBinds(params string[] folders) => [.. folders.SelectMany(folder => (string[])["--dev-bind", folder, folder])];

    // The index right after the `--dev-bind / /` seed.
    private static int AfterTheSeed(List<string> list)
        => Enumerable.Range(0, list.Count - 2).First(index => list[index] is "--dev-bind" && list[index + 1] is "/" && list[index + 2] is "/") + 3;

    // The index right after the `<flag> <path> <path>` triple, which the list must hold exactly once.
    private static int AfterTheTriple(List<string> list, string flag, string path)
    {
        Assert.Equal(1, IdentityBindCount(list, flag, path));
        string[] triple = [flag, path, path];
        return Enumerable.Range(0, list.Count - 2).First(index => list.Skip(index).Take(3).SequenceEqual(triple, StringComparer.Ordinal)) + 3;
    }

    // The argument list of a sandbox over the fixture home `home` (none when null) with the given writable and read-only paths
    // and gate stores.
    private static List<string> BuiltWithStores(string? home, IReadOnlyList<string> writable, IReadOnlyList<string> readOnly, params string[] stores)
    {
        BuildSandbox sandbox = new(readOnly, writable, Bubblewrap, home is null ? null : new RestoreHome(home, []), GateStores: stores);
        return [.. BuildSandboxArguments.Build(sandbox, "/w", "dotnet", [])];
    }

    // The argument list of a sandbox over the fixture home `home`, started in `workingDirectory`, with the given writable paths
    // (in that order) and the one gate store `store`.
    private static List<string> BuiltFrom(string workingDirectory, string home, IReadOnlyList<string> writable, string store)
    {
        BuildSandbox sandbox = new([], writable, Bubblewrap, new RestoreHome(home, []), GateStores: [store]);
        return [.. BuildSandboxArguments.Build(sandbox, workingDirectory, "dotnet", [])];
    }

    // The refusal of a gate store that is not a directory at its own spelling; `reached` is what it resolves to.
    private static string NotInPlaceRefusal(string store, string reached)
        => $"the gate store {store} is not a directory at its own spelling ({reached}); the sandbox cannot keep the gate's tool folders in it in place (decision 0009, #1506)";

    // A store outside the home: the store and the folders above it that the home's block does not mount, top-down, right after
    // that block and before the device mounts and --proc.
    [Fact]
    public void Build_AGateStoreOutsideTheHome_MountsItAndTheFoldersAboveItRightAfterTheHomesAncestors()
    {
        using TempDirectory temp = new();
        (string root, string home) = RealHomeTree(temp);
        string store = MadeUnder(root, "s", "nuget");

        List<string> list = BuiltWithStores(home, [], [], store);

        string[] expected = [.. AncestorBlock(home), .. IdentityDevBinds(Path.Combine(root, "s"), store), .. DeviceIpc(), "--proc"];
        Assert.Equal(expected, list.Skip(AfterTheSeed(list)).Take(expected.Length), StringComparer.Ordinal);
    }

    // No restore home (the probe's shape): the store and every folder above it other than /, top-down, right after the seed.
    [Fact]
    public void Build_AGateStoreWithNoRestoreHome_MountsEveryFolderAboveItRightAfterTheSeed()
    {
        using TempDirectory temp = new();
        (string root, _) = RealHomeTree(temp);
        string store = MadeUnder(root, "s", "nuget");

        List<string> list = BuiltWithStores(home: null, [], [], store);

        string[] expected = [.. AncestorBlock(store), .. IdentityDevBinds(store), .. DeviceIpc(), "--proc"];
        Assert.Equal(expected, list.Skip(AfterTheSeed(list)).Take(expected.Length), StringComparer.Ordinal);
    }

    // Two stores sharing their parent: each folder is mounted once, in the stores' order.
    [Fact]
    public void Build_TwoGateStoresSharingAParent_MountEachFolderOnce()
    {
        using TempDirectory temp = new();
        (string root, string home) = RealHomeTree(temp);
        string first = MadeUnder(root, "s", "a");
        string second = MadeUnder(root, "s", "b");

        List<string> list = BuiltWithStores(home, [], [], first, second, first);

        string[] expected = [.. AncestorBlock(home), .. IdentityDevBinds(Path.Combine(root, "s"), first, second), .. DeviceIpc(), "--proc"];
        Assert.Equal(expected, list.Skip(AfterTheSeed(list)).Take(expected.Length), StringComparer.Ordinal);
    }

    // The guard: a store under the home lies under the read-only $HOME bind and gets no bind of its own; the home's block is
    // followed by the device mounts and --proc as before #1506.
    [Fact]
    public void Build_AGateStoreUnderTheHome_AddsNoBind()
    {
        using TempDirectory temp = new();
        (_, string home) = RealHomeTree(temp);
        string store = MadeUnder(home, ".nuget", "packages");

        List<string> list = BuiltWithStores(home, [], [], store);

        _ = AssertAncestorBlockAfterTheSeed(list, home);
        Assert.Equal(0, IdentityBindCount(list, "--dev-bind", store));
        Assert.Equal(0, IdentityBindCount(list, "--dev-bind", home));
    }

    // Stage B: a store strictly inside a writable root gets the folders from the root's child down to it mounted on
    // themselves, right after the writable bind (which covered Stage A's mounts there) and before the read-only binds; the
    // writable root itself gets no second bind there.
    [Fact]
    public void Build_AGateStoreInsideAWritableRoot_IsMountedAgainRightAfterTheWritableBinds()
    {
        using TempDirectory temp = new();
        (string root, string home) = RealHomeTree(temp);
        string writable = MadeUnder(root, "w");
        string store = MadeUnder(writable, "x", "nuget");
        string gateId = MadeUnder(store, "sy11a.lint");

        List<string> list = BuiltWithStores(home, [writable], [gateId], store);

        string[] expected = [.. IdentityDevBinds(Path.Combine(writable, "x"), store), "--ro-bind", gateId, gateId];
        Assert.Equal(expected, list.Skip(AfterTheTriple(list, "--bind", writable)).Take(expected.Length), StringComparer.Ordinal);
        Assert.Equal(1, IdentityBindCount(list, "--dev-bind", writable));
    }

    // A folder between the root and the store that is itself a writable root is a mount already and is skipped: only the
    // store follows the last writable bind.
    [Fact]
    public void Build_AFolderAboveTheStoreThatIsAWritableRoot_IsSkipped()
    {
        using TempDirectory temp = new();
        (string root, string home) = RealHomeTree(temp);
        string inner = MadeUnder(root, "w", "x");
        string writable = Path.GetDirectoryName(inner)!;
        string store = MadeUnder(inner, "nuget");

        List<string> list = BuiltWithStores(home, [writable, inner], [], store);

        int after = AfterTheTriple(list, "--bind", inner);
        Assert.Equal(IdentityDevBinds(store), list.Skip(after).Take(3), StringComparer.Ordinal);
        Assert.NotEqual("--dev-bind", list[after + 3], StringComparer.Ordinal);
        Assert.Equal(1, IdentityBindCount(list, "--dev-bind", inner));
    }

    // A folder between the root and the store that contains another writable root: its bind would cover that root's mount,
    // so the sandbox is refused, in full.
    [Fact]
    public void Build_AFolderAboveTheStoreThatContainsAnEarlierMount_IsRefused()
    {
        using TempDirectory temp = new();
        (string root, string home) = RealHomeTree(temp);
        string writable = MadeUnder(root, "w");
        string folder = Path.Combine(writable, "x");
        string store = MadeUnder(folder, "nuget");
        string run = MadeUnder(folder, "run");

        string refusal = Refusal(new BuildSandbox([], [writable, run], Bubblewrap, new RestoreHome(home, []), GateStores: [store]));

        Assert.Equal(
            $"the folder {folder} above the gate store {store} is or contains the mount {run} the sandbox makes before it; mounting the folder on itself to keep the store in place would cover that mount; point NUGET_PACKAGES at a folder outside the repository and the other writable roots of the sandbox (decision 0009, #1506)",
            refusal);
    }

    // The review's nested layout: the run directory <repo>/build/run is a writable root bound after the repository, itself
    // mounted, and the store lies under it. The folder between them, <repo>/build, contains the run directory's mount, so it
    // cannot be pinned without covering it: refused, fail closed. Only the start is pinned (the remedy wording varies).
    [Fact]
    public void Build_AStoreUnderAWritableRootNestedInAnEarlierOne_IsRefused()
    {
        using TempDirectory temp = new();
        (string root, string home) = RealHomeTree(temp);
        string store = MadeUnder(root, "repo", "build", "run", "nuget");
        string run = Path.GetDirectoryName(store)!;
        string repository = Path.Combine(root, "repo");

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => BuiltWithStores(home, [repository, run], [], store));

        Assert.StartsWith(
            $"the folder {Path.Combine(repository, "build")} above the gate store {store} is or contains the mount {run} the sandbox makes before it;",
            refusal.Message,
            StringComparison.Ordinal);
    }

    // A store spelled through a link, or a regular file at the store's path: the sandbox would not know which folders keep it
    // in place, so it is refused, naming what the spelling resolves to.
    [Theory]
    [InlineData("link")]
    [InlineData("file")]
    public void Build_AGateStoreThatIsNotADirectoryAtItsOwnSpelling_IsRefused(string shape)
    {
        using TempDirectory temp = new();
        (string root, string home) = RealHomeTree(temp);
        string store = Path.Combine(root, "s", "nuget");
        _ = Directory.CreateDirectory(Path.Combine(root, "s"));
        string reached = store;
        if (shape is "link")
        {
            reached = MadeUnder(root, "real");
            _ = Directory.CreateSymbolicLink(store, reached);
        }
        else
        {
            File.WriteAllText(store, "a file");
        }

        string refusal = Refusal(new BuildSandbox([], [], Bubblewrap, new RestoreHome(home, []), GateStores: [store]));

        Assert.Equal(NotInPlaceRefusal(store, reached), refusal);
    }

    // The follow-up review's first layout: the working directory <repo>/src is a writable path, but the repository covers it,
    // so it gets no --bind of its own (#1396) and is no mount point. A store inside it gets the working directory and itself
    // mounted on themselves right after the repository's bind, and no refusal. Vacuity: fails on the commit before the
    // follow-up ("Stage B pins every folder that is not actually a mount"), which skipped <repo>/src as a writable root.
    [Fact]
    public void Build_AGateStoreInsideTheCoveredWorkingDirectory_MountsTheWorkingDirectoryAndTheStore()
    {
        using TempDirectory temp = new();
        (string root, string home) = RealHomeTree(temp);
        string source = MadeUnder(root, "u", "r", "src");
        string repository = Path.GetDirectoryName(source)!;
        string store = MadeUnder(source, "packages");

        List<string> list = BuiltFrom(source, home, [repository, source], store);

        Assert.Equal(0, IdentityBindCount(list, "--bind", source));
        string[] expected = IdentityDevBinds(source, store);
        Assert.Equal(expected, list.Skip(AfterTheTriple(list, "--bind", repository)).Take(expected.Length), StringComparer.Ordinal);
    }

    // The follow-up review's second layout: the restore's packages root bound writable BEFORE the repository holding it, whose
    // later bind covers that mount. The packages root at <repo>/.packages, or deeper at <repo>/a/.packages, is the store: the
    // folders from the repository's child down to it are mounted on themselves after the repository's bind, and no refusal.
    // Vacuity: both rows fail on the commit before the follow-up, which counted the covered packages root as a mount and
    // refused the deeper one (and bound nothing after the repository for the other).
    [Theory]
    [InlineData("at")]
    [InlineData("deeper")]
    public void Build_APackagesRootBoundBeforeTheRepositoryHoldingIt_IsMountedAfterTheRepositorysBind(string depth)
    {
        using TempDirectory temp = new();
        (string root, string home) = RealHomeTree(temp);
        string repository = MadeUnder(root, "srv", "repo");
        string[] between = depth is "at" ? [] : [Path.Combine(repository, "a")];
        string packages = MadeUnder(depth is "at" ? repository : between[0], ".packages");

        List<string> list = BuiltFrom(repository, home, [packages, repository], packages);

        string[] expected = IdentityDevBinds([.. between, packages]);
        Assert.Equal(expected, list.Skip(AfterTheTriple(list, "--bind", repository)).Take(expected.Length), StringComparer.Ordinal);
    }
}
