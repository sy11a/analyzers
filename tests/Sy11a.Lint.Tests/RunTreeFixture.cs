using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1417: the run tree of a TMPDIR outside /tmp and outside $HOME (a /var/tmp setup), on fixture directories. The fixture root
/// is the test's temp directory when that lies outside /tmp and /run (local-ci's TMPDIR is ~/.cache/sy11a-ci/tmp),
/// /var/tmp otherwise (skipped where neither is writable); every path is its resolved spelling, so the plans' resolve-as-spelled rules (#1404, #1415) never meet it.
/// The fixture $HOME is <c>&lt;root&gt;/home</c>, so the run's temp root <c>&lt;root&gt;/vt/sy11a-run</c> lies outside it and
/// outside every tmpfs of the sandbox: the open root the plans close. <c>&lt;root&gt;/vt</c> is the TMPDIR, user-owned, so a
/// sandbox can rename it - the replant route. A fixture may place $HOME deeper (#1456: <c>&lt;root&gt;/g/p/home</c>, so the
/// folders above it are the test's own). The fixture also carries the real-bwrap helpers of its rows: the skip when bwrap is
/// missing or untrusted, the shell run through BuildProcess, the probe files in the repository and the two plans.
/// </summary>
internal sealed class RunTreeFixture : IDisposable
{
    public const string TheBuild = "build";

    public const string TheRestore = "restore";

    private const string Shell = "/bin/sh";

    public RunTreeFixture(string prefix, string home = "home")
    {
        Root = PathHelper.ResolveFinal(CreateRoot(prefix)) ?? throw new InvalidOperationException("the fixture root does not resolve");
        Home = Directory.CreateDirectory(Path.Combine(Root, home)).FullName;
        Repository = Directory.CreateDirectory(Path.Combine(Root, "repo")).FullName;
        TempDirectory = Directory.CreateDirectory(Path.Combine(Root, "vt")).FullName;
        RunTempRoot = Directory.CreateDirectory(Path.Combine(TempDirectory, "sy11a-run")).FullName;
        RunDirectory = Directory.CreateDirectory(Path.Combine(RunTempRoot, "build")).FullName;
        HomePackages = Directory.CreateDirectory(Path.Combine(Home, ".nuget", "packages")).FullName;
    }

    public string Root { get; }

    public string Home { get; }

    public string Repository { get; }

    // The TMPDIR the run's temp root was created under: the temp root's user-owned parent.
    public string TempDirectory { get; }

    public string RunTempRoot { get; }

    public string RunDirectory { get; }

    // The restore network programs a restore plan of this fixture stamps (#1438 part b): the host's setpriv, unshare and pasta once
    // RequireUsableBubblewrapAsync found them usable, fixed paths before.
    public RestoreNetworkPrograms Network { get; private set; } = AnyRestoreNetwork.Programs;

    // The default packages root, under the read-only $HOME: neither writable nor pinned.
    public string HomePackages { get; }

    public void Dispose() => Directory.Delete(Root, recursive: true);

    // The request of a run whose run temp root is RunTempRoot (Trust.RunTempRoot) and whose handed temp root is `tempRoot`
    // (RunTempRoot itself, or a graph read's root under it). The repository is the build working directory.
    public BuildRequest Request(string netCoreRoot, string dotnet, string? packagesRoot = null, string? tempRoot = null, string? runTempRoot = null)
    {
        return BuildRequestBuilder.Full(
            Repository,
            dotnet,
            new TrustRoots(packagesRoot ?? HomePackages, netCoreRoot, sdkVersion: null, Repository) { RunTempRoot = runTempRoot ?? RunTempRoot },
            tempRoot: tempRoot ?? RunTempRoot,
            workingDirectory: Repository);
    }

    // The plan of the given kind over `request`, with the fixture home as a plain RestoreHome (no throwaways).
    public BuildSandbox Plan(string plan, BuildRequest request, string bubblewrap)
    {
        RestoreHome home = new(Home, []);
        return plan is TheBuild
            ? BuildSandboxPlan.For(request, RunDirectory, bubblewrap, home)
            : BuildSandboxPlan.ForRestore(request, RunDirectory, bubblewrap, Network, home);
    }

    // The command as the build's program, started by BuildProcess the way the restore and the build start dotnet.
    public async Task<BuildProcessResult> RunShellAsync(BuildSandbox sandbox, string command, CancellationToken cancellationToken)
    {
        BuildProcessResult result = await BuildProcess.RunAsync(Shell, ["-c", command], Repository, environment: null, sandbox, cancellationToken);
        Assert.NotNull(result.Output);
        return result;
    }

    // A probe file in the writable repository, and its trimmed text.
    public string Probe(string name) => Path.Combine(Repository, name);

    public string ReadProbe(string name) => File.ReadAllText(Probe(name)).Trim();

    // The trusted, working bwrap of this host, and (#1438 part b) its trusted, working setpriv, unshare and pasta, which the restore
    // plan then starts; the row skips where one is missing, untrusted or user namespaces are blocked.
    public async Task<string> RequireUsableBubblewrapAsync(CancellationToken cancellationToken)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        SandboxProgramResolution resolution = BuildSandboxProbe.ResolveBubblewrap(Repository);
        Assert.SkipUnless(resolution is { Refused: null, Path: { } }, "bwrap is not on a trusted PATH entry of this host");
        if (!await BuildSandboxProbe.IsAvailableAsync(resolution.Path, BuildSandboxProbe.ProbeTimeout, cancellationToken))
        {
            Assert.Skip("bwrap is missing or user namespaces are blocked on this host.");
        }

        Network = await AnyRestoreNetwork.RequireUsableAsync(Repository, resolution.Path, cancellationToken);
        return resolution.Path;
    }

    // Moves the temp root's parent away and plants another tree at the temp root's spelling, as sandboxed code could: the
    // directories and files of the old tree come back at the old spelling (so every bind of the plan still finds its source),
    // as new inodes.
    public void ReplantTheTempRoot()
    {
        string away = TempDirectory + "-away";
        Directory.Move(TempDirectory, away);
        CopyTree(Path.Combine(away, Path.GetFileName(RunTempRoot)), RunTempRoot);
    }

    // The index of the flag pair `flag path` in an argument list, or -1.
    public static int IndexOfPair(IReadOnlyList<string> list, string flag, string path)
    {
        for (int index = 0; index + 1 < list.Count; index++)
        {
            if (list[index] == flag && list[index + 1] == path)
            {
                return index;
            }
        }

        return -1;
    }

    // The sandbox's own tmpfs destinations, in order: /dev/shm (#1474) and /run where the host has them, and /tmp.
    public static List<string> OwnTmpfs()
    {
        string[] mounts = ["/dev/shm", .. BuildSandboxArguments.TmpfsMounts];
        return [.. mounts.Where(mount => mount is "/tmp" || Directory.Exists(mount))];
    }

    // Every `--tmpfs` destination of an argument list, in order.
    public static List<string> TmpfsDestinations(IReadOnlyList<string> list)
        => [.. Enumerable.Range(0, list.Count - 1).Where(index => list[index] is "--tmpfs").Select(index => list[index + 1])];

    private static void CopyTree(string source, string destination)
    {
        _ = Directory.CreateDirectory(destination);
        foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            _ = Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(destination, Path.GetRelativePath(source, file)));
        }
    }

    private static string CreateRoot(string prefix)
    {
        string temp = PathHelper.ResolveFinal(Path.GetTempPath()) ?? Path.GetTempPath();
        bool closed = BuildSandboxArguments.TmpfsMounts.Any(mount => BuildSandboxPlan.PathEqualsOrUnder(temp, mount));
        if (!closed)
        {
            return Directory.CreateTempSubdirectory(prefix).FullName;
        }

        // A sandboxed test run (a read-only root, its TMPDIR on the closed /tmp) has no place for an open run temp root.
        try
        {
            return Directory.CreateDirectory(Path.Combine("/var/tmp", prefix + Guid.NewGuid().ToString("N"))).FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"the test's temp directory lies under /tmp and /var/tmp is not writable here ({ex.Message}): no open run temp root to place");
            throw;
        }
    }
}
