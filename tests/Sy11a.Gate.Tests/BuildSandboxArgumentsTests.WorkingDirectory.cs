namespace Sy11a.Gate.Tests;

// #1473: bwrap's --chdir runs inside the sandbox, after every mount. A working directory under a mount Build closes with a
// tmpfs (/tmp, /run where the host has it, the home tmpfs folders such as <home>/.cache, a closed root) is visible there only
// when a bind of the plan (a writable path, a read-only path but the read-only $HOME's own entry, a mount destination) is it or
// an ancestor of it; otherwise bwrap fails with "Can't chdir" (local-ci's checkout under ~/.cache/sy11a-ci, the arch restore
// started in the caller's cwd). Build refuses that plan before bwrap starts, naming the folder and the closed mount. On the base
// commit (2cf21024b) every refusal row here fails: the plan was built and bwrap failed later.
public sealed partial class BuildSandboxArgumentsTests
{
    // A root that does not exist on any host: the guard judges spellings, and it runs before the builder reads the closed
    // roots from the file system, so a refusal row needs none of it to exist.
    private const string AbsentRoot = "/sy11a-absent-1473";

    private static string UnboundWorkingDirectoryMessage(string workingDirectory, string mount)
        => $"sandbox working directory {workingDirectory} lies under {mount}, which the sandbox closes with a tmpfs, and no bind of the plan mounts it back; bwrap could not chdir into it; start the step in a folder the plan binds (decision 0009, #1473)";

    private static BuildSandboxException RefusedWorkingDirectory(BuildSandbox sandbox, string workingDirectory)
        => Assert.Throws<BuildSandboxException>(() => BuildSandboxArguments.Build(sandbox, workingDirectory, "dotnet", []));

    // The mount the refusal names for a fixture path under `inner`: the guard takes the closed mounts in Build's order, /tmp
    // first, so a fixture tree under a TMPDIR in /tmp is named by /tmp, and one under a TMPDIR elsewhere (local-ci's, under
    // ~/.cache) by `inner` itself.
    private static string ClosedMountOf(string path, string inner)
        => PathHelper.EqualsOrUnder(path, BuildSandboxArguments.TmpMount, StringComparison.Ordinal) ? BuildSandboxArguments.TmpMount : inner;

    [Theory]
    [InlineData("/tmp")]
    [InlineData("/tmp/sy11a-absent-1473")]
    [InlineData("/tmp/sy11a-absent-1473/a/b")]
    public void Build_AWorkingDirectoryUnderTheClosedTmpWithNoBind_IsRefusedNamingTmp(string workingDirectory)
    {
        BuildSandboxException refused = RefusedWorkingDirectory(new BuildSandbox([], [], Bubblewrap), workingDirectory);

        Assert.Equal(UnboundWorkingDirectoryMessage(workingDirectory, "/tmp"), refused.Message);
    }

    // The one part of /run a plan may name (#1465) is still under the closed /run: unbound, bwrap could not chdir into it.
    [Fact]
    public void Build_AWorkingDirectoryUnderTheUsersRuntimeDirectoryWithNoBind_IsRefusedNamingRun()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && Directory.Exists("/run"), "this host has no /run, so no sandbox closes it");
        string workingDirectory = WithUid("/run/user/{uid}/sy11a-absent-1473");

        BuildSandboxException refused = RefusedWorkingDirectory(new BuildSandbox([], [], Bubblewrap), workingDirectory);

        Assert.Equal(UnboundWorkingDirectoryMessage(workingDirectory, "/run"), refused.Message);
    }

    // The local-ci shape of the bug: the working directory under <home>/.cache, which a sandbox with that home closes, and no
    // bind over it.
    [Fact]
    public void Build_AWorkingDirectoryUnderTheHomeCacheWithNoBind_IsRefused()
    {
        using TempDirectory temp = new();
        string home = HomeWith(temp, ".cache");
        string cache = Path.Combine(home, ".cache");
        string workingDirectory = Path.Combine(cache, "sy11a-ci", "wt-pr", "bin");

        BuildSandboxException refused = RefusedWorkingDirectory(new BuildSandbox([], [], Bubblewrap, new RestoreHome(home, [])), workingDirectory);

        Assert.Equal(UnboundWorkingDirectoryMessage(workingDirectory, ClosedMountOf(workingDirectory, cache)), refused.Message);
    }

    [Theory]
    [InlineData("closed")]
    [InlineData("closed/w")]
    public void Build_AWorkingDirectoryUnderAClosedRootWithNoBind_IsRefusedNamingTheRoot(string relative)
    {
        const string closed = AbsentRoot + "/closed";
        string workingDirectory = AbsentRoot + "/" + relative;

        BuildSandboxException refused = RefusedWorkingDirectory(new BuildSandbox([], [], Bubblewrap, ClosedRoots: [closed]), workingDirectory);

        Assert.Equal(UnboundWorkingDirectoryMessage(workingDirectory, closed), refused.Message);
    }

    // A writable path under the closed /tmp mounts back its own subtree only: a working directory beside it stays hidden, a
    // sibling is no ancestor.
    [Fact]
    public void Build_AWorkingDirectoryBesideAWritablePathUnderTmp_IsRefused()
    {
        const string workingDirectory = "/tmp/sy11a-absent-1473/work";

        BuildSandboxException refused = RefusedWorkingDirectory(new BuildSandbox([], ["/tmp/sy11a-absent-1473/run"], Bubblewrap), workingDirectory);

        Assert.Equal(UnboundWorkingDirectoryMessage(workingDirectory, "/tmp"), refused.Message);
    }

    // The plans the guard admits: the working directory is a writable path, lies under one or under a read-only path, lies
    // under a closed home folder or a closed root that a writable path under it mounts back, or lies outside every closed mount.
    [Theory]
    [InlineData("is writable")]
    [InlineData("under writable")]
    [InlineData("under read-only")]
    [InlineData("under a bound home cache")]
    [InlineData("under a bound closed root")]
    [InlineData("outside")]
    public void Build_AWorkingDirectoryThePlanBindsOrNoTmpfsCloses_IsAdmitted(string shape)
    {
        using TempDirectory temp = new();
        (BuildSandbox sandbox, string workingDirectory) = AdmittedWorkingDirectoryPlan(temp, shape);

        List<string> list = [.. BuildSandboxArguments.Build(sandbox, workingDirectory, "dotnet", [])];

        Assert.Equal(workingDirectory, list[list.IndexOf("--chdir") + 1]);
    }

    private static (BuildSandbox Sandbox, string WorkingDirectory) AdmittedWorkingDirectoryPlan(TempDirectory temp, string shape)
    {
        string folder = Directory.CreateDirectory(temp.Combine("folder")).FullName;
        if (shape is "under a bound home cache")
        {
            string home = HomeWith(temp, ".cache");
            string checkout = Directory.CreateDirectory(Path.Combine(home, ".cache", "checkout")).FullName;
            return (new BuildSandbox([], [checkout], Bubblewrap, new RestoreHome(home, [])), Path.Combine(checkout, "bin"));
        }

        if (shape is "under a bound closed root")
        {
            string run = Directory.CreateDirectory(Path.Combine(folder, "run")).FullName;
            return (new BuildSandbox([], [run], Bubblewrap, ClosedRoots: [folder]), Path.Combine(run, "w"));
        }

        return shape switch
        {
            "is writable" => (new BuildSandbox([], [folder], Bubblewrap), folder),
            "under writable" => (new BuildSandbox([], [folder], Bubblewrap), Path.Combine(folder, "a", "b")),
            "under read-only" => (new BuildSandbox([folder], [], Bubblewrap), Path.Combine(folder, "a")),
            "outside" => (new BuildSandbox([], [], Bubblewrap), "/w"),
            _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, "unknown admitted shape"),
        };
    }
}
