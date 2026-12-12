using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1473, the argument lists of both plans when the run's TMPDIR lies under the read-only $HOME: the read-only bind stops
/// writes, not connect() to the .NET diagnostics sockets or open() of the debugger FIFOs the host's builds keep there, nor the
/// read of a sibling run's tree. Outside the home folders the plans close the resolved TMPDIR as a whole (not only the run's
/// temp root under it) with a tmpfs remounted read-only after the last bind, and pin nothing for it; under ~/.cache the
/// folder's own tmpfs closes it and the plans add no tmpfs of their own. The rows set the process TMPDIR, which is process
/// wide, so the class runs in the serial collection. Fixture directories only (<see cref="RunTreeFixture"/>), no process
/// starts. On the base commit (8147d6a44) every row fails: a root under $HOME was left open.
/// </summary>
[Collection(RestoreHomeBindsTests.SerialName)]
[UnsupportedOSPlatform("windows")]
public sealed class RunTreeClosureHomeTempDirectoryPlanTests : IDisposable
{
    private const string Bubblewrap = "/usr/bin/bwrap";

    private readonly RunTreeFixture _tree = new("sy11a-closure-home-");

    private readonly string _netCore;

    private readonly string _dotnet;

    public RunTreeClosureHomeTempDirectoryPlanTests()
    {
        _netCore = Directory.CreateDirectory(Path.Combine(_tree.Root, "dotnet")).FullName;
        _dotnet = Path.Combine(_netCore, "dotnet");
        File.WriteAllText(_dotnet, string.Empty);
    }

    public void Dispose() => _tree.Dispose();

    // <home>/<placement> is the TMPDIR, the run's temp root <TMPDIR>/sy11a-run under it; `closed` (relative to the home) is the
    // one tmpfs the plan adds beyond the sandbox's own, and it is remounted read-only after the last bind.
    [Theory]
    [InlineData(RunTreeFixture.TheBuild, "t", "t")]
    [InlineData(RunTreeFixture.TheRestore, "t", "t")]
    [InlineData(RunTreeFixture.TheBuild, ".cache/t", ".cache")]
    [InlineData(RunTreeFixture.TheRestore, ".cache/t", ".cache")]
    public void ARunTempRootInATempDirectoryUnderTheHome_IsClosedWithTheWholeTempDirectoryOrItsHomeFolder(string plan, string placement, string closed)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        string temp = Directory.CreateDirectory(Path.Combine(_tree.Home, placement)).FullName;
        string tempRoot = Directory.CreateDirectory(Path.Combine(temp, "sy11a-run")).FullName;
        string runDirectory = Directory.CreateDirectory(Path.Combine(tempRoot, "build")).FullName;
        string closedPath = Path.Combine(_tree.Home, closed);
        using EnvironmentScope scope = new(("TMPDIR", temp));

        BuildSandbox sandbox = Plan(plan, _tree.Request(_netCore, _dotnet, tempRoot: tempRoot, runTempRoot: tempRoot), runDirectory);
        List<string> list = [.. BuildSandboxArguments.Build(sandbox, _tree.Repository, "/usr/bin/dotnet", ["build"])];

        Assert.Equal([.. RunTreeFixture.OwnTmpfs(), closedPath], RunTreeFixture.TmpfsDestinations(list), StringComparer.Ordinal);
        int home = RunTreeFixture.IndexOfPair(list, "--ro-bind", _tree.Home);
        int tmpfs = RunTreeFixture.IndexOfPair(list, "--tmpfs", closedPath);
        Assert.True(home >= 0 && tmpfs > home, "the closing tmpfs must come after the read-only $HOME.");
        Assert.True(tmpfs < RunTreeFixture.IndexOfPair(list, "--bind", runDirectory), "the run directory must be bound back after the closing tmpfs.");
        int[] binds = [.. Enumerable.Range(0, list.Count).Where(index => list[index] is "--bind" or "--ro-bind")];
        Assert.True(RunTreeFixture.IndexOfPair(list, "--remount-ro", closedPath) > binds.Max(), "the closing tmpfs must be remounted read-only after the last bind.");
        Assert.DoesNotContain(
            sandbox.PinnedRoots ?? [],
            pin => BuildSandboxPlan.PathEqualsOrUnder(pin.Path, closedPath));
    }

    // #1473 (PR #1484 review minor 2): $HOME spelled through a linked parent (<root>/lnk -> <root>, as /home -> /var/home)
    // while the TMPDIR comes resolved (<root>/home/t): the closed TMPDIR lies under the REAL home, so it gets no pin (the
    // folders above it are read-only in the sandbox); before the minors only the spelling counted and it was pinned.
    [Fact]
    public void AClosedTempDirectoryUnderTheRealPathOfALinkedHome_GetsNoPin()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        string temp = Directory.CreateDirectory(Path.Combine(_tree.Home, "t")).FullName;
        string tempRoot = Directory.CreateDirectory(Path.Combine(temp, "sy11a-run")).FullName;
        string runDirectory = Directory.CreateDirectory(Path.Combine(tempRoot, "build")).FullName;
        string linkedHome = Path.Combine(Directory.CreateSymbolicLink(Path.Combine(_tree.Root, "lnk"), _tree.Root).FullName, Path.GetFileName(_tree.Home));
        using EnvironmentScope scope = new(("TMPDIR", temp));

        (IReadOnlyList<string>? roots, IReadOnlyList<SandboxRootPin>? pins) = RunTreeClosure.For(
            _tree.Request(_netCore, _dotnet, tempRoot: tempRoot, runTempRoot: tempRoot), new RestoreHome(linkedHome, []), [_tree.Repository, runDirectory]);

        Assert.Equal([temp], roots ?? [], StringComparer.Ordinal);
        Assert.DoesNotContain(pins ?? [], pin => BuildSandboxPlan.PathEqualsOrUnder(pin.Path, temp));
    }

    private BuildSandbox Plan(string plan, BuildRequest request, string runDirectory)
    {
        RestoreHome home = new(_tree.Home, []);
        return plan is RunTreeFixture.TheBuild
            ? BuildSandboxPlan.For(request, runDirectory, Bubblewrap, home)
            : BuildSandboxPlan.ForRestore(request, runDirectory, Bubblewrap, AnyRestoreNetwork.Programs, home);
    }
}
