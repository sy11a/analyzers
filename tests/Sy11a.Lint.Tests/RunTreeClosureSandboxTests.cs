using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1417, the two false-green routes of a run temp root outside /tmp and $HOME (a TMPDIR such as /var/tmp), run through
/// BuildProcess against the plans: (A) the restore hard-links a gate-verified package of the .nuget throwaway to a path beside
/// the temp root, which the build could write later under the read-only bind; (B) a sandbox moves the temp root's parent away
/// and plants another tree at its spelling for the build retry. The closing tmpfs makes the link fail and the root immovable
/// (only the bound entries are visible under it), and the pins refuse a replanted tree before the next sandbox starts and
/// after the one that planted it ended. The rows with a real bwrap skip where it is missing or user namespaces are blocked;
/// the swap-before-start rows start a stand-in bwrap that records whether it ran. The prepared rows point the process HOME at
/// the fixture home, so the class runs alone.
/// </summary>
[Collection(RestoreHomeBindsTests.SerialName)]
public sealed class RunTreeClosureSandboxTests : IDisposable
{
    private const string Shell = "/bin/sh";

    private const string TheBuild = RunTreeFixture.TheBuild;

    private const string TheRestore = RunTreeFixture.TheRestore;

    private const UnixFileMode UserOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly RunTreeFixture _tree = new("sy11a-closure-run-");

    private readonly string _dotnet = RealPackages.RealDotnet();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string NetCore => Path.GetDirectoryName(_dotnet) ?? _dotnet;

    public void Dispose() => _tree.Dispose();

    // Route A: the restore's code links the gate-verified package at its source spelling (the .nuget throwaway under the temp
    // root) to a path beside the temp root, on the same file system. Under the closing tmpfs the source spelling is not there,
    // and a bind is a mount of its own: the link fails and its target never appears.
    [Fact]
    public async Task TheRestore_CannotHardLinkAThrowawayPackageBesideTheTempRootAsync()
    {
        string bubblewrap = await _tree.RequireUsableBubblewrapAsync(Token);
        (RestoreHome home, BuildRequest request) = PrepareColdHome(bubblewrap);
        string package = WriteThrowawayPackage(home);
        string target = Path.Combine(_tree.TempDirectory, "hl");
        BuildSandbox restore = BuildSandboxPlan.ForRestore(request, _tree.RunDirectory, bubblewrap, _tree.Network, home);

        BuildProcessResult result = await _tree.RunShellAsync(restore, $"/bin/ln '{package}' '{target}' 2> '{Probe("ln.err")}'; echo $? > '{Probe("ln.rc")}'", Token);

        Assert.Equal(0, result.ExitCode);
        Assert.NotEqual("0", ReadProbe("ln.rc"), StringComparer.Ordinal);
        Assert.False(File.Exists(target), "the hard link out of the .nuget throwaway reached the host: " + ReadProbe("ln.err"));
        Assert.Equal("genuine", await File.ReadAllTextAsync(package, Token));
    }

    // Route B's first half, in the restore: the temp root is a mount point under the closing tmpfs, so a rename of it fails,
    // and the sandbox lists under it only what the plan binds - the host's other entries (an unbound gate file) stay hidden.
    [Fact]
    public async Task TheTempRoot_CannotBeMovedAndShowsOnlyItsBoundEntriesAsync()
    {
        string bubblewrap = await _tree.RequireUsableBubblewrapAsync(Token);
        (RestoreHome home, BuildRequest request) = PrepareColdHome(bubblewrap);
        await File.WriteAllTextAsync(Path.Combine(_tree.RunTempRoot, "unbound-gate-file.props"), "<Project />", Token);
        string moved = Path.Combine(_tree.TempDirectory, "moved");
        BuildSandbox restore = BuildSandboxPlan.ForRestore(request, _tree.RunDirectory, bubblewrap, _tree.Network, home);
        string command = $"/bin/ls -A '{_tree.RunTempRoot}' > '{Probe("ls.out")}' 2>&1; "
            + $"/bin/mv '{_tree.RunTempRoot}' '{moved}' 2> '{Probe("mv.err")}'; echo $? > '{Probe("mv.rc")}'";

        BuildProcessResult result = await _tree.RunShellAsync(restore, command, Token);

        Assert.Equal(0, result.ExitCode);
        Assert.NotEqual("0", ReadProbe("mv.rc"), StringComparer.Ordinal);
        Assert.False(Directory.Exists(moved), "the sandbox moved the run temp root.");
        Assert.True(Directory.Exists(_tree.RunDirectory), "the run tree is gone from its spelling.");
        List<string> listed = [.. ReadProbe("ls.out").Split('\n', StringSplitOptions.RemoveEmptyEntries)];
        HashSet<string> bound = BoundEntriesUnderTheTempRoot(restore);
        Assert.DoesNotContain("unbound-gate-file.props", listed, StringComparer.Ordinal);
        Assert.Contains("build", listed, StringComparer.Ordinal);
        Assert.All(listed, entry => Assert.Contains(entry, bound));
    }

    // Route B: the first build moves the temp root's parent (user-owned, outside every mount) away and plants another tree at
    // the temp root's spelling. The run itself throws once the sandbox ended, naming the root - before the closure check, the
    // retry's reset or the next plan's binds read anything of the planted tree.
    [Fact]
    public async Task ATreeReplantedByTheBuild_IsRefusedAfterTheSandboxEndedAsync()
    {
        string bubblewrap = await _tree.RequireUsableBubblewrapAsync(Token);
        (RestoreHome home, BuildRequest request) = PrepareColdHome(bubblewrap);
        BuildSandbox build = BuildSandboxPlan.For(request, _tree.RunDirectory, bubblewrap, home);
        string planted = Path.Combine(_tree.RunTempRoot, "planted");
        string command = $"/bin/mv '{_tree.TempDirectory}' '{_tree.TempDirectory}-away' && /bin/mkdir -p '{_tree.RunDirectory}' && echo planted > '{planted}'";

        BuildSandboxException refused = await Assert.ThrowsAsync<BuildSandboxException>(async () => await _tree.RunShellAsync(build, command, Token));

        Assert.True(File.Exists(planted), "the sandboxed command did not replant the tree, so the row proves nothing.");
        AssertMentions(refused, $"the run's temp root {_tree.RunTempRoot} is no longer the directory the plan pinned (after the sandbox ended)", "#1417");
    }

    // The swap between the plan and the run (a previous sandbox of the run, or anything else): the run throws before the
    // sandbox starts, and the sandbox program never runs.
    [Theory]
    [InlineData(TheBuild)]
    [InlineData(TheRestore)]
    public async Task ATempRootSwappedBetweenThePlanAndTheRun_IsRefusedBeforeTheSandboxStartsAsync(string plan)
    {
        RequireLinux();
        (string bubblewrap, string ran) = StandInBubblewrap();
        BuildSandbox sandbox = Plan(plan, _tree.Request(NetCore, _dotnet), bubblewrap);
        _tree.ReplantTheTempRoot();

        BuildSandboxException refused = await Assert.ThrowsAsync<BuildSandboxException>(async () => await _tree.RunShellAsync(sandbox, "exit 0", Token));

        AssertMentions(refused, $"the run's temp root {_tree.RunTempRoot} is no longer the directory the plan pinned (before the sandbox starts)", "#1417");
        Assert.False(File.Exists(ran), "the sandbox program ran over a swapped run tree.");
    }

    // A packages root outside $HOME (both plans bind it by its spelling: writable in the restore, read-only in the build),
    // swapped by a rename of its parent: refused before the sandbox starts, naming the packages root.
    [Theory]
    [InlineData(TheBuild)]
    [InlineData(TheRestore)]
    public async Task APackagesRootSwappedByAParentRename_IsRefusedBeforeTheSandboxStartsAsync(string plan)
    {
        RequireLinux();

        (BuildSandboxException refused, string packages, bool ran) = await RunOverARootReplantedByAParentRenameAsync(
            plan, Path.Combine("pp", "packages"), root => _tree.Request(NetCore, _dotnet, packagesRoot: root));

        AssertMentions(refused, $"the packages root {packages} is no longer the directory the plan pinned (before the sandbox starts)", "#1417");
        Assert.False(ran, "the sandbox program ran over a swapped packages root.");
    }

    // #1421: an SDK root outside $HOME and /tmp (a user-owned /opt/dotnet, here <root>/sp/sdk), which both plans bind
    // read-only by its spelling, replaced by a rename of its parent and a new directory at the spelling: refused before the
    // sandbox starts, naming the SDK root and its remedy, and the sandbox program never runs.
    [Theory]
    [InlineData(TheBuild)]
    [InlineData(TheRestore)]
    public async Task AnSdkRootReplantedByAParentRename_IsRefusedBeforeTheSandboxStartsAsync(string plan)
    {
        RequireLinux();

        (BuildSandboxException refused, string sdk, bool ran) = await RunOverARootReplantedByAParentRenameAsync(
            plan, Path.Combine("sp", "sdk"), root => _tree.Request(root, _dotnet));

        AssertMentions(
            refused,
            $"the SDK root {sdk} is no longer the directory the plan pinned (before the sandbox starts)",
            "install the SDK under the read-only $HOME, or under directories the sandboxed code cannot rename (#1421)");
        Assert.False(ran, "the sandbox program ran over a replanted SDK root.");
    }

    // The control of the row above: the same plan over the SDK root left in place starts the sandbox program.
    [Fact]
    public async Task AnSdkRootLeftInPlace_StartsTheSandboxAsync()
    {
        RequireLinux();
        (string bubblewrap, string ran) = StandInBubblewrap();
        string sdk = Directory.CreateDirectory(Path.Combine(_tree.Root, "sp", "sdk")).FullName;
        BuildSandbox sandbox = Plan(TheBuild, _tree.Request(sdk, _dotnet), bubblewrap);

        _ = await _tree.RunShellAsync(sandbox, "exit 0", Token);

        Assert.True(File.Exists(ran), "the sandbox program did not run over an unchanged SDK root.");
    }

    // Prepare creates a missing packages root outside $HOME, so the restore binds it as a mount of its own (a hard link out of it
    // is EXDEV) instead of letting the sandboxed restore create it through the writable host root.
    [Fact]
    public void Prepare_CreatesAMissingPackagesRootOutsideTheHome_AndTheRestoreBindsIt()
    {
        RequireLinux();
        string packages = Path.Combine(_tree.Root, "outside-packages", "packages");
        BuildRequest request = _tree.Request(NetCore, _dotnet, packagesRoot: packages);

        RestoreHome home = Prepare(request, bubblewrap: null);

        Assert.True(Directory.Exists(packages), "Prepare left the outside-$HOME packages root missing.");
        BuildSandbox restore = BuildSandboxPlan.ForRestore(request, _tree.RunDirectory, "/usr/bin/bwrap", AnyRestoreNetwork.Programs, home);
        List<string> list = [.. BuildSandboxArguments.Build(restore, _tree.Repository, Shell, ["-c", "exit 0"])];
        Assert.True(RunTreeFixture.IndexOfPair(list, "--bind", packages) >= 0, "the restore does not bind the packages root writable.");
    }

    // A missing packages root outside $HOME that cannot be created is the plan's refusal, naming it - never a restore that
    // creates it through the writable host root.
    [Fact]
    public void Prepare_AMissingPackagesRootOutsideTheHomeThatCannotBeCreated_IsRefusedNamingIt()
    {
        RequireLinux();
        string parent = Directory.CreateDirectory(Path.Combine(_tree.Root, "read-only-parent")).FullName;
        string packages = Path.Combine(parent, "packages");
        BuildRequest request = _tree.Request(NetCore, _dotnet, packagesRoot: packages);
        SetMode(parent, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => Prepare(request, bubblewrap: null));

            AssertMentions(refused, $"the packages root {packages} outside $HOME does not exist and cannot be created", "#1417");
            Assert.False(Directory.Exists(packages));
        }
        finally
        {
            SetMode(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // The review's m1: a missing packages root outside $HOME spelled through a link is held to its spelling (#1409) before
    // Prepare creates anything, so no directory is made at the link's target.
    [Fact]
    public void Prepare_AMissingPackagesRootOutsideTheHomeSpelledThroughALink_IsRefusedAndNothingIsCreatedAtTheTarget()
    {
        RequireLinux();
        string spelled = Directory.CreateDirectory(Path.Combine(_tree.Root, "spelled")).FullName;
        string real = Directory.CreateDirectory(Path.Combine(spelled, "real")).FullName;
        _ = Directory.CreateSymbolicLink(Path.Combine(spelled, "l"), real);
        string packages = Path.Combine(spelled, "l", "pk");
        BuildRequest request = _tree.Request(NetCore, _dotnet, packagesRoot: packages);

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => Prepare(request, bubblewrap: null));

        AssertMentions(refused, $"the packages root {packages} resolves to {Path.Combine(real, "pk")}", "#1409");
        Assert.False(Directory.Exists(Path.Combine(real, "pk")), "Prepare created the packages root at the link's target.");
    }

    // The review's m1: the missing packages root outside $HOME and the missing ancestor made with it are the user's own (0700),
    // as a run directory of the gate is created.
    [Fact]
    public void Prepare_AMissingPackagesRootOutsideTheHomeAndItsMissingAncestor_AreCreatedUserOnly()
    {
        RequireLinux();
        string ancestor = Path.Combine(_tree.Root, "missing-ancestor");
        string packages = Path.Combine(ancestor, "packages");
        BuildRequest request = _tree.Request(NetCore, _dotnet, packagesRoot: packages);

        _ = Prepare(request, bubblewrap: null);

        Assert.Equal(UserOnly, ModeOf(ancestor));
        Assert.Equal(UserOnly, ModeOf(packages));
    }

    // The review's m4: the outside-$HOME packages root is a bind of its own in the restore, so a hard link from a package in it
    // to a path beside it fails with EXDEV, while the target directory itself is writable from the sandbox (the failure is the
    // mount boundary, not a read-only target).
    [Fact]
    public async Task TheRestore_CannotHardLinkAPackageOutOfTheBoundOutsidePackagesRootAsync()
    {
        OutsidePackagesRun run = await PrepareOutsidePackagesRunAsync();
        string beside = Directory.CreateDirectory(Path.Combine(_tree.Root, "beside")).FullName;
        string target = Path.Combine(beside, "hl.dll");
        BuildSandbox restore = BuildSandboxPlan.ForRestore(run.Request, _tree.RunDirectory, run.Bubblewrap, _tree.Network, run.Home);
        string command = $"LC_ALL=C /bin/ln '{run.Package.Dll}' '{target}' 2> '{Probe("ln.err")}'; echo $? > '{Probe("ln.rc")}'; "
            + $"echo probe > '{Path.Combine(beside, "probe")}'; echo $? > '{Probe("probe.rc")}'";

        BuildProcessResult result = await _tree.RunShellAsync(restore, command, Token);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("0", ReadProbe("probe.rc"));
        Assert.NotEqual("0", ReadProbe("ln.rc"), StringComparer.Ordinal);
        Assert.Contains("cross-device", ReadProbe("ln.err"), StringComparison.Ordinal);
        Assert.False(File.Exists(target), "the hard link out of the outside packages root reached the host.");
    }

    // The review's m4: a hard link to a gate-verified file of the outside-$HOME packages root made BEFORE the run (by a sandbox
    // that did not bind the root as a mount of its own) is the route a build writes through, under its read-only bind of the
    // root. The closure check refuses the file though its bytes are the listed ones, and the build sandbox shows the write the
    // refusal keeps from being loaded.
    [Fact]
    public async Task APreExistingHardLinkOutOfTheOutsidePackagesRoot_IsRefusedByTheClosureCheckAsync()
    {
        OutsidePackagesRun run = await PrepareOutsidePackagesRunAsync();
        string link = Path.Combine(_tree.Root, "pre-existing-hl.dll");
        _ = File.CreateHardLink(link, run.Package.Dll);

        ToolProblem problem = Assert.IsType<ToolProblem>(PostRestoreClosureCheck.Verify(run.Package.Closure, run.Packages, selfPolicy: false));

        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains($"dll {SecondNamePackage.Id} {SecondNamePackage.Version} {SecondNamePackage.DllRelative} has 2 hard links", problem.Message, StringComparison.Ordinal);
        Assert.Contains("#1417", problem.Message, StringComparison.Ordinal);
        BuildSandbox build = BuildSandboxPlan.For(run.Request, _tree.RunDirectory, run.Bubblewrap, run.Home);
        BuildProcessResult result = await _tree.RunShellAsync(build, $"echo swapped > '{link}'", Token);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("swapped", (await File.ReadAllTextAsync(run.Package.Dll, Token)).Trim());
    }

    // The two m4 rows' run: a usable bwrap, the outside-$HOME packages root <root>/outside-packages/packages, the request and
    // the prepared restore home over it, and a gate-verified package written into the root.
    private async Task<OutsidePackagesRun> PrepareOutsidePackagesRunAsync()
    {
        string bubblewrap = await _tree.RequireUsableBubblewrapAsync(Token);
        string packages = Path.Combine(_tree.Root, "outside-packages", "packages");
        BuildRequest request = _tree.Request(NetCore, _dotnet, packagesRoot: packages);
        RestoreHome home = Prepare(request, bubblewrap);
        return new OutsidePackagesRun(bubblewrap, packages, request, home, SecondNamePackage.Write(packages));
    }

    private sealed record OutsidePackagesRun(string Bubblewrap, string Packages, BuildRequest Request, RestoreHome Home, SecondNamePackage Package);

    // The plan over a root <root>/<parent>/<name> made for `requestFor`, the parent then renamed away and a new directory
    // planted at the root's spelling, and the sandbox run over it: the refusal, the root and whether the sandbox program ran.
    private async Task<(BuildSandboxException Refused, string Root, bool Ran)> RunOverARootReplantedByAParentRenameAsync(
        string plan, string relativeRoot, Func<string, BuildRequest> requestFor)
    {
        (string bubblewrap, string ran) = StandInBubblewrap();
        string root = Directory.CreateDirectory(Path.Combine(_tree.Root, relativeRoot)).FullName;
        string parent = Path.GetDirectoryName(root)!;
        BuildSandbox sandbox = Plan(plan, requestFor(root), bubblewrap);
        Directory.Move(parent, parent + "-away");
        _ = Directory.CreateDirectory(root);
        BuildSandboxException refused = await Assert.ThrowsAsync<BuildSandboxException>(async () => await _tree.RunShellAsync(sandbox, "exit 0", Token));
        return (refused, root, File.Exists(ran));
    }

    // The modes are read on Linux only (RequireLinux); the guard is the platform analyzer's.
    private static UnixFileMode ModeOf(string path) => OperatingSystem.IsLinux() ? File.GetUnixFileMode(path) : default;

    private BuildSandbox Plan(string plan, BuildRequest request, string bubblewrap) => _tree.Plan(plan, request, bubblewrap);

    // The cold fixture home prepared the way the stage prepares it: the default packages root under $HOME is covered by the
    // .nuget throwaway under the run temp root, the run's effective packages root.
    private (RestoreHome Home, BuildRequest Request) PrepareColdHome(string bubblewrap)
    {
        Directory.Delete(_tree.HomePackages);
        BuildRequest request = _tree.Request(NetCore, _dotnet);
        RestoreHome home = Prepare(request, bubblewrap);
        Assert.NotNull(home.EffectivePackagesRoot);
        Assert.True(BuildSandboxPlan.PathEqualsOrUnder(home.EffectivePackagesRoot, _tree.RunTempRoot), "the effective packages root is not the run tree's own.");
        return (home, request);
    }

    private RestoreHome Prepare(BuildRequest request, string? bubblewrap)
    {
        using EnvironmentScope scope = new(("HOME", _tree.Home));
        return RestoreHomeBinds.Prepare(request, _tree.RunTempRoot, _tree.RunDirectory, bubblewrap);
    }

    // A package the restore wrote into the throwaway, the file the closure check hashes.
    private static string WriteThrowawayPackage(RestoreHome home)
    {
        string directory = Directory.CreateDirectory(Path.Combine(home.EffectivePackagesRoot!, "sy11a.analyzers", "1.0.0", "analyzers")).FullName;
        string package = Path.Combine(directory, "Sy11a.Analyzers.dll");
        File.WriteAllText(package, "genuine");
        return package;
    }

    // The entry names directly under the temp root that some bind of the plan mounts or passes through.
    private HashSet<string> BoundEntriesUnderTheTempRoot(BuildSandbox sandbox)
    {
        IReadOnlyList<string> list = BuildSandboxArguments.Build(sandbox, _tree.Repository, Shell, ["-c", "exit 0"]);
        HashSet<string> entries = [with(StringComparer.Ordinal)];
        for (int index = 0; index + 2 < list.Count; index++)
        {
            if (list[index] is "--bind" or "--ro-bind" or "--dev-bind"
                && BuildSandboxPlan.PathEqualsOrUnder(list[index + 2], _tree.RunTempRoot)
                && list[index + 2] != _tree.RunTempRoot)
            {
                _ = entries.Add(Path.GetRelativePath(_tree.RunTempRoot, list[index + 2]).Split(Path.DirectorySeparatorChar)[0]);
            }
        }

        return entries;
    }

    // A stand-in for bwrap: it records that it ran and exits 0.
    private (string Bubblewrap, string Ran) StandInBubblewrap()
    {
        string ran = Path.Combine(_tree.Root, "bwrap-ran");
        string program = Path.Combine(_tree.Root, "stand-in-bwrap");
        File.WriteAllText(program, $"#!/bin/sh\necho ran > '{ran}'\n");
        SetMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return (program, ran);
    }

    // The rows that set a mode run on Linux only (RequireLinux); the guard is the platform analyzer's.
    private static void SetMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        File.SetUnixFileMode(path, mode);
    }

    private string Probe(string name) => _tree.Probe(name);

    private string ReadProbe(string name) => _tree.ReadProbe(name);

    private static void AssertMentions(BuildSandboxException exception, params string[] parts)
    {
        foreach (string part in parts)
        {
            Assert.Contains(part, exception.Message, StringComparison.Ordinal);
        }
    }

    private static void RequireLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
}
