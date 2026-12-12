using System.Diagnostics;
using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The fixture of the rows that plan sy11a-arch's two tool sandboxes (<see cref="ToolRestoreSandbox"/>, <see cref="ToolLoadSandbox"/>)
/// over a fixture tree: a home, a repository, a run directory, a stand-in dotnet, a tool directory, the run's packages folder
/// (<see cref="ToolPackages.RunFolder"/>, created) and the host packages root (<see cref="ToolPackages.HostRoot"/>, missing: the
/// plans create it) under one temp root resolved through its links (#1369 S3). It points <c>HOME</c> at the fixture home and clears <c>XDG_CACHE_HOME</c> and
/// <c>NUGET_PACKAGES</c>; all three are process wide, so only the tests of <see cref="ProcessStateGroup"/> use it, and they are
/// put back on dispose.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class ToolPlanFixture : IDisposable
{
    // Any path: the plans stamp the bwrap they are given, they never resolve one.
    public const string AnyBubblewrap = "/usr/bin/bwrap";

    public const string Restore = "restore";

    public const string Load = "load";

    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    // Any paths: the restore plan stamps the network programs it is given (#1438 part b), it never resolves them.
    public static readonly RestoreNetworkPrograms AnyNetwork = new("/usr/bin/setpriv", "/usr/bin/unshare", "/usr/bin/pasta");

    private readonly ProcessStateScope _state = new("HOME", "XDG_CACHE_HOME", "NUGET_PACKAGES");

    public ToolPlanFixture(string prefix)
    {
        Root = RealPath.Of(Directory.CreateTempSubdirectory(prefix).FullName);
        Environment.SetEnvironmentVariable("HOME", Folder("home"));
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", value: null);
        Environment.SetEnvironmentVariable("NUGET_PACKAGES", value: null);
    }

    public string Root { get; }

    public string Home => Path.Combine(Root, "home");

    public string Repository => Folder("repo");

    public string Run => Folder("run");

    public string Sdk => Folder("dotnet");

    public string Tool => Folder("tool");

    // The run's packages folder (#1369 S3): ToolPackages.ForRun creates it before the plans, so the fixture does too.
    public string RunFolder => Folder("run-packages");

    // The host packages root, NuGet's fallback folder: missing until a plan creates it (ToolHostPackagesRoot), so a refused plan
    // that leaves no such folder created nothing.
    public string HostRoot => Path.Combine(Root, "host-packages");

    public ToolPackages Packages => new(RunFolder, HostRoot);

    public string Dotnet
    {
        get
        {
            string dotnet = Path.Combine(Sdk, "dotnet");
            if (!File.Exists(dotnet))
            {
                File.WriteAllText(dotnet, "stand-in");
            }

            return dotnet;
        }
    }

    public static string Subject(string plan) => plan is Restore ? ToolRestoreSandbox.SandboxSubject : ToolLoadSandbox.SandboxSubject;

    // A directory under the fixture root, created 0700 when missing (an existing one keeps its mode).
    public string Folder(string relative) => Directory.CreateDirectory(Path.Combine(Root, relative), Private).FullName;

    public string Link(string relative, string target)
    {
        string link = Path.Combine(Root, relative);
        _ = Directory.CreateSymbolicLink(link, target);
        return link;
    }

    // One plan of the given kind; `packages` defaults to the fixture's run folder and host root, `repository` to the fixture's repository;
    // `workspace` is the profile workspace of a `--workspace` run (#1447), none by default; `network` the restore's network
    // programs (#1438 part b), AnyNetwork by default - a row that runs the plan passes the decision's; `run` the run directory,
    // the fixture's by default; `tool` the running tool's directory both plans bind read-only (#1369 S3-2), the fixture's by default.
    public BuildSandbox Plan(string plan, string? repository = null, ToolPackages? packages = null, string bubblewrap = AnyBubblewrap, string? workspace = null, RestoreNetworkPrograms? network = null, string? run = null, string? tool = null)
    {
        string target = repository ?? Repository;
        ToolPackages folders = packages ?? Packages;
        string runDirectory = run ?? Run;
        string toolDirectory = tool ?? Tool;
        return plan is Restore
            ? ToolRestoreSandbox.Plan(bubblewrap, network ?? AnyNetwork, target, runDirectory, Dotnet, folders, toolDirectory, workspace)
            : ToolLoadSandbox.Plan(bubblewrap, target, runDirectory, Dotnet, folders, toolDirectory, workspace);
    }

    // #1508: whether the fixture root lies under /tmp or /run, which every sandbox closes with a tmpfs: a gate store there is
    // exempt from BuildSandbox.GateStores (GateToolDirectories.UnderAClosedMount), so the plans pin none of the fixture's.
    public bool UnderAClosedTmpfs => BuildSandboxArguments.TmpfsMounts.Any(mount => PathHelper.EqualsOrUnder(Root, mount, StringComparison.Ordinal));

    // #1508: a row that expects the fixture's gate stores pinned skips off Linux and where the fixture root lies under /tmp or
    // /run (UnderAClosedTmpfs), as the lint's real-bwrap store rows do (BuildSandboxGateStoreBwrapTests).
    public void SkipUnlessStoresArePinned()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the tool sandboxes are Linux only (decision 0009)");
        Assert.SkipWhen(UnderAClosedTmpfs, "the temp root lies under /tmp or /run, which the sandbox closes; set TMPDIR elsewhere (local-ci does)");
    }

    // `--dev-bind F F` for each of `folders`, in order.
    public static string[] IdentityDevBinds(IEnumerable<string> folders) => [.. folders.SelectMany(folder => (string[])["--dev-bind", folder, folder])];

    // The index right after the block that mounts every folder above `home` other than / on itself, top-down, right after the
    // `--dev-bind / /` seed (#1456); the row fails when the seed or the block is not there.
    public static int AfterTheHomeAncestors(List<string> arguments, string home)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        string[] above = [.. SelfAndAncestors(Path.GetDirectoryName(home)!).Where(folder => folder is not "/").Reverse()];
        Assert.NotEmpty(above);
        int seed = arguments.FindIndex(argument => string.Equals(argument, "--dev-bind", StringComparison.Ordinal));
        Assert.Equal(["--dev-bind", "/", "/"], arguments.GetRange(seed, 3));
        string[] block = IdentityDevBinds(above);
        Assert.Equal(block, arguments.GetRange(seed + 3, block.Length), StringComparer.Ordinal);
        return seed + 3 + block.Length;
    }

    // The directories from `path` up to the file system root, `path` first.
    public static IEnumerable<string> SelfAndAncestors(string path)
    {
        for (string? level = path; !string.IsNullOrEmpty(level); level = Path.GetDirectoryName(level))
        {
            yield return level;
        }
    }

    // An entry of the given kind at `path`: a "directory", a "file" holding a `gitdir:` pointer to `pointed`, or (any other
    // kind) a dangling link.
    public static void PlantEntry(string path, string kind, string pointed)
    {
        if (kind is "directory")
        {
            _ = Directory.CreateDirectory(path);
        }
        else if (kind is "file")
        {
            File.WriteAllText(path, $"gitdir: {pointed}\n");
        }
        else
        {
            _ = File.CreateSymbolicLink(path, path + "-nowhere");
        }
    }

    // Each of `paths` is bound read-only by the plan, none writable.
    public static void AssertReadOnly(BuildSandbox sandbox, params string[] paths)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        Assert.All(paths, path =>
        {
            Assert.Contains(path, sandbox.ReadOnlyPaths, StringComparer.Ordinal);
            Assert.DoesNotContain(path, sandbox.WritablePaths, StringComparer.Ordinal);
        });
    }

    // The plan's pins: each of `expected` is pinned, and all of them hold right after the plan.
    public static IReadOnlyList<SandboxRootPin> PinsOf(BuildSandbox sandbox, params string[] expected)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        IReadOnlyList<SandboxRootPin> pins = Assert.IsType<IReadOnlyList<SandboxRootPin>>(sandbox.PinnedRoots, exactMatch: false);
        HashSet<string> pinned = new(pins.Select(pin => pin.Path), StringComparer.Ordinal);
        Assert.All(expected, path => Assert.True(pinned.Contains(path), path + " is not pinned"));
        SandboxRootPin.RequireUnchanged(pins, SandboxRootPin.BeforeStart);
        return pins;
    }

    // The comparison after the sandbox refuses the pins.
    public static BuildSandboxException PinRefusal(IReadOnlyList<SandboxRootPin> pins)
        => Assert.Throws<BuildSandboxException>(() => SandboxRootPin.RequireUnchanged(pins, SandboxRootPin.AfterExit));

    // Runs /bin/sh in a real bwrap under `sandbox` and tries to write `x` into each of `files`; answers its stdout lines,
    // `wrote <file>` or `refused <file>: <error>`, one per file. A run that fails, exits non-zero or answers another count fails the row. The sandbox
    // starts the way BuildProcess starts it (BuildSandboxArguments.Command): bwrap by the plan's path, or for a restore the
    // plan's setpriv, unshare and pasta chain in front of it (#1438 part b).
    public static async Task<string[]> WriteInBwrapAsync(BuildSandbox sandbox, string workingDirectory, IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        const string script = "for f; do if out=$( (printf x > \"$f\") 2>&1 ); then echo \"wrote $f\"; else echo \"refused $f: $out\"; fi; done";
        string[] lines = await SandboxAttacks.RunInBwrapAsync(sandbox, workingDirectory, script, files, cancellationToken);
        Assert.Equal(files.Count, lines.Length);
        return lines;
    }

    // The write into `file` failed read-only (EROFS).
    public static void AssertRefusedReadOnly(string[] lines, string file) => SandboxAttacks.AssertRefusedReadOnly(lines, file);

    // Runs WriteInBwrapAsync under `sandbox` over each of `closed` and a probe file in `repository`: every write into `closed`
    // fails read-only (EROFS) and leaves the file as it was (its content, or still absent), and the probe is written.
    public static async Task AssertWritesRefusedAsync(BuildSandbox sandbox, string repository, IReadOnlyList<string> closed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(closed);
        List<string?> before = [];
        foreach (string file in closed)
        {
            before.Add(await ContentOrNullAsync(file, cancellationToken));
        }

        string probe = Path.Combine(repository, "probe");
        string[] lines = await WriteInBwrapAsync(sandbox, repository, [.. closed, probe], cancellationToken);

        for (int index = 0; index < closed.Count; index++)
        {
            AssertRefusedReadOnly(lines, closed[index]);
            Assert.Equal(before[index], await ContentOrNullAsync(closed[index], cancellationToken));
        }

        Assert.Contains("wrote " + probe, lines, StringComparer.Ordinal);
        Assert.Equal("x", await File.ReadAllTextAsync(probe, cancellationToken));
    }

    // The text of `file`, or null when there is none.
    private static async Task<string?> ContentOrNullAsync(string file, CancellationToken cancellationToken)
        => File.Exists(file) ? await File.ReadAllTextAsync(file, cancellationToken) : null;

    // A FIFO at `path`, made by mkfifo.
    public static async Task MakeFifoAsync(string path, CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = new("mkfifo") { UseShellExecute = false };
        startInfo.ArgumentList.Add(path);
        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("mkfifo did not start");
        await process.WaitForExitAsync(cancellationToken);
        Assert.Equal(0, process.ExitCode);
    }

    // #1513: makes the local store `store` a packages root the plans know (HostPackagesRoot.KnownRoots: the host root, the
    // cleared NUGET_PACKAGES, `<home>/.nuget/packages`): the fixture home's `.nuget/packages` is `store` itself when that is its
    // spelling, else a link to it (known roots compare by real path). Nothing process wide changes.
    public void KnowStore(string store)
    {
        string defaultRoot = Path.Combine(Folder(Path.Combine("home", ".nuget")), "packages");
        if (string.Equals(defaultRoot, store, StringComparison.Ordinal))
        {
            return;
        }

        _ = Directory.CreateSymbolicLink(defaultRoot, store);
    }

    // #1513: the refusal of the local store `store`, which is none of the known roots of the fixture's plans (the host root and
    // the fixture home's `.nuget/packages`; NUGET_PACKAGES is cleared), in the words of `plan`.
    public string UnknownStoreRefusal(string store, string plan) =>
        $"the gate's local tool store {store} is not a NuGet packages root the run knows (the known roots: {HostRoot}, {Path.Combine(Home, ".nuget", "packages")}); a global or --tool-path layout launched as dotnet <dll> through a link at .store reads as a local one, so {Subject(plan)} cannot tell where the gate's launchers and store lie to keep them read-only; restore the tool into one of the known roots, or run the gate with NUGET_PACKAGES set to that store (decision 0009, #1513)";

    // #1510, #1513: the plan of the given kind over `repository` and `tool` refuses with exactly `expected`, and the host root,
    // the one bind the plan creates, is not there (shared by the whole-folder rows, SYA1201).
    public void AssertRefusedCreatingNothing(string plan, string repository, string tool, string expected)
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => Plan(plan, repository: repository, tool: tool));

        Assert.Equal(expected, refusal.Message, StringComparer.Ordinal);
        Assert.False(Path.Exists(HostRoot), "the refused plan created the host packages root");
    }

    // The trusted, working bwrap a real-bwrap row without the restore network runs, probed from `directory`; the row skips off
    // Linux and on a host without one (#1369 S4-2a, one copy for the load rows, SYA1201).
    public static async Task<string> BubblewrapOrSkipAsync(string directory, CancellationToken cancellationToken)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the tool sandboxes are Linux only (decision 0009)");
        BubblewrapDecision decision = await BuildSandboxProbe.ResolveAvailableAsync(directory, cancellationToken);
        Assert.SkipUnless(decision.TryGetPath(out string? bubblewrap, out _), "no trusted, working bwrap on this host");
        return bubblewrap;
    }

    // The trusted, working bwrap the real-bwrap rows run, with the decision's restore network programs (#1438 part b); the row
    // skips off Linux and on a host without them.
    public async Task<(string Bubblewrap, RestoreNetworkPrograms Network)> BubblewrapOrSkipAsync(CancellationToken cancellationToken)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the tool sandboxes are Linux only (decision 0009)");
        BubblewrapDecision decision = await BuildSandboxProbe.ResolveAvailableAsync(Repository, cancellationToken);
        Assert.SkipUnless(decision.TryGetPath(out string? bubblewrap, out _) && decision.Network is not null, "no trusted, working bwrap, setpriv, unshare and pasta on this host");
        return (bubblewrap, decision.Network);
    }

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(Root);
    }
}
