using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.Tests;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1417, the argument lists of both plans: a run temp root outside /tmp and /run (/run/user before #1465) (a TMPDIR such as
/// /var/tmp) gets a tmpfs of its own, after the /tmp and /run tmpfs and, since #1473, after the read-only $HOME (a tmpfs before
/// that bind is covered by it) and before every other bind, so the sandbox sees only what the plan binds from the run tree. A
/// graph read closes the run's temp root, not its own graph-read root under it. #1473: a temp root under the read-only $HOME
/// is closed too (the bind stops writes, not connect() to a socket or open() of a FIFO there), and its tmpfs is remounted
/// read-only after the last bind; both plans set DOTNET_EnableDiagnostics=0. Controls: a temp root under /tmp, or at or under
/// a writable path of the plan gets none.
/// #1421: an SDK root outside $HOME and /tmp the gate cannot pin (a dangling link) or cannot read (EACCES, ENAMETOOLONG) refuses
/// both plans. Unix only (links and modes).
/// Fixture directories only (<see cref="RunTreeFixture"/>), no process starts.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class RunTreeClosurePlanTests : IDisposable
{
    private const string Bubblewrap = "/usr/bin/bwrap";

    private const string TheBuild = "build";

    private const string TheRestore = "restore";

    private const string UnderTmp = "under /tmp";

    private const string AtAWritablePath = "at the repository";

    private const string UnderAWritablePath = "under the repository";

    private const string ADanglingLink = "a dangling link";

    private const string AnUnsearchableParent = "an unsearchable parent";

    private const string ANameTooLong = "a name too long";

    private readonly RunTreeFixture _tree = new("sy11a-closure-plan-");

    private readonly string _netCore;

    private readonly string _dotnet;

    // The directory the unsearchable-parent row locks, opened again before the fixture is deleted.
    private string? _locked;

    public RunTreeClosurePlanTests()
    {
        _netCore = Directory.CreateDirectory(Path.Combine(_tree.Root, "dotnet")).FullName;
        _dotnet = Path.Combine(_netCore, "dotnet");
        File.WriteAllText(_dotnet, string.Empty);
    }

    public void Dispose()
    {
        if (_locked is { } locked)
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        _tree.Dispose();
    }

    [Theory]
    [InlineData(TheBuild)]
    [InlineData(TheRestore)]
    public void AnOpenRunTempRoot_IsClosedWithATmpfsAfterTheOtherTmpfsAndBeforeTheReadOnlyHome(string plan)
    {
        RequireLinux();

        List<string> list = Arguments(plan, _tree.Request(_netCore, _dotnet), _tree.RunDirectory);

        int closed = RunTreeFixture.IndexOfPair(list, "--tmpfs", _tree.RunTempRoot);
        Assert.True(closed >= 0, $"the {plan} plan does not close the run temp root {_tree.RunTempRoot}: {string.Join(' ', list)}");
        Assert.True(closed > RunTreeFixture.IndexOfPair(list, "--tmpfs", "/tmp"), "the closing tmpfs must come after the /tmp tmpfs.");
        if (Directory.Exists("/run"))
        {
            Assert.True(closed > RunTreeFixture.IndexOfPair(list, "--tmpfs", "/run"), "the closing tmpfs must come after the /run tmpfs.");
        }

        int home = RunTreeFixture.IndexOfPair(list, "--ro-bind", _tree.Home);
        Assert.True(home >= 0, "the read-only $HOME is not bound.");
        Assert.True(closed > home, "the closing tmpfs must come after the read-only $HOME.");
        Assert.True(closed < FirstBindAfter(list, home), "the closing tmpfs must come before every bind after the read-only $HOME.");
        Assert.True(closed < RunTreeFixture.IndexOfPair(list, "--bind", _tree.RunDirectory), "the run directory must be bound back after the closing tmpfs.");
        Assert.Equal(-1, RunTreeFixture.IndexOfPair(list, "--remount-ro", _tree.RunTempRoot));
    }

    // #1473: a temp root under the read-only $HOME (outside the run's TMPDIR, so the root itself is what the plans close) is
    // closed with a tmpfs after the read-only $HOME and before every other bind, and that tmpfs is remounted read-only after
    // the last bind: the bind stopped writes there, not connect() to a socket or open() of a FIFO, nor the read of a sibling
    // run's tree.
    [Theory]
    [InlineData(TheBuild)]
    [InlineData(TheRestore)]
    public void ARunTempRootUnderTheHome_IsClosedAfterTheReadOnlyHomeAndRemountedReadOnly(string plan)
    {
        RequireLinux();
        string tempRoot = Directory.CreateDirectory(Path.Combine(_tree.Home, "tmp", "sy11a-run")).FullName;
        List<string> list = ArgumentsWithRunTempRoot(plan, tempRoot);

        Assert.Equal([.. RunTreeFixture.OwnTmpfs(), tempRoot], RunTreeFixture.TmpfsDestinations(list), StringComparer.Ordinal);
        int closed = RunTreeFixture.IndexOfPair(list, "--tmpfs", tempRoot);
        int home = RunTreeFixture.IndexOfPair(list, "--ro-bind", _tree.Home);
        Assert.True(home >= 0 && closed > home, "the closing tmpfs must come after the read-only $HOME.");
        Assert.True(closed < FirstBindAfter(list, home), "the closing tmpfs must come before every bind after the read-only $HOME.");
        int remount = RunTreeFixture.IndexOfPair(list, "--remount-ro", tempRoot);
        int[] binds = [.. Enumerable.Range(0, list.Count).Where(index => list[index] is "--bind" or "--ro-bind")];
        Assert.True(remount > binds.Max(), "the closing tmpfs must be remounted read-only after the last bind.");
    }

    // #1473: no .NET process in either plan opens its diagnostics socket or its debugger FIFOs: DOTNET_EnableDiagnostics=0,
    // once, in the environment block before --chdir.
    [Theory]
    [InlineData(TheBuild)]
    [InlineData(TheRestore)]
    public void BothPlans_SetDotnetEnableDiagnosticsToZero(string plan)
    {
        RequireLinux();

        SandboxArgumentExpectations.AssertDiagnosticsOff(Arguments(plan, _tree.Request(_netCore, _dotnet), _tree.RunDirectory));
    }

    // The graph read hands a root under the run's own (Trust.RunTempRoot): the run's root is closed, once, and the graph-read
    // root under it is not closed on its own.
    [Theory]
    [InlineData(TheBuild)]
    [InlineData(TheRestore)]
    public void AGraphRead_ClosesTheRunTempRootAndNotItsOwnRoot(string plan)
    {
        RequireLinux();
        string graphRoot = Directory.CreateDirectory(Path.Combine(_tree.RunTempRoot, "graph-1")).FullName;
        string graphRunDirectory = Directory.CreateDirectory(Path.Combine(graphRoot, "build")).FullName;

        List<string> list = Arguments(plan, _tree.Request(_netCore, _dotnet, tempRoot: graphRoot), graphRunDirectory);

        List<string> tmpfs = RunTreeFixture.TmpfsDestinations(list);
        _ = Assert.Single(tmpfs, destination => destination == _tree.RunTempRoot);
        Assert.DoesNotContain(graphRoot, tmpfs, StringComparer.Ordinal);
    }

    // The controls: /tmp is closed already, and a writable bind at or over the root would cover a tmpfs (that placement is
    // refused before any plan, RunTempRootPlacement): no tmpfs beyond /dev/shm, /tmp and /run. (Under the home is no control
    // since #1473: ARunTempRootUnderTheHome_IsClosedAfterTheReadOnlyHomeAndRemountedReadOnly.)
    [Theory]
    [InlineData(TheBuild, UnderTmp)]
    [InlineData(TheRestore, UnderTmp)]
    [InlineData(TheBuild, AtAWritablePath)]
    [InlineData(TheRestore, AtAWritablePath)]
    [InlineData(TheBuild, UnderAWritablePath)]
    [InlineData(TheRestore, UnderAWritablePath)]
    public void ARunTempRootAnotherMountOrAWritableBindCovers_GetsNoTmpfs(string plan, string placement)
    {
        RequireLinux();
        string tempRoot = placement switch
        {
            UnderTmp => Path.Combine("/tmp", "sy11a-closure-" + Guid.NewGuid().ToString("N")),
            AtAWritablePath => _tree.Repository,
            _ => Directory.CreateDirectory(Path.Combine(_tree.Repository, "obj", "sy11a-run")).FullName,
        };
        List<string> list = ArgumentsWithRunTempRoot(plan, tempRoot);

        Assert.Equal(RunTreeFixture.OwnTmpfs(), RunTreeFixture.TmpfsDestinations(list), StringComparer.Ordinal);
    }

    // #1421: an SDK root outside $HOME and /tmp the gate cannot pin or read is refused by both plans before any sandbox
    // starts, naming the SDK root and the remedy, never left unpinned (fail closed): a dangling link at its spelling is
    // pinned and the pin refuses it; a spelling under a directory the gate cannot search (EACCES) or with a name longer than
    // the file system allows (ENAMETOOLONG) is refused naming the errno - only ENOENT reads as missing.
    [Theory]
    [InlineData(TheBuild, ADanglingLink)]
    [InlineData(TheRestore, ADanglingLink)]
    [InlineData(TheBuild, AnUnsearchableParent)]
    [InlineData(TheRestore, AnUnsearchableParent)]
    [InlineData(TheBuild, ANameTooLong)]
    [InlineData(TheRestore, ANameTooLong)]
    public void AnSdkRootTheGateCannotPinOrRead_IsRefusedByBothPlans(string plan, string shape)
    {
        RequireLinux();
        (string sdk, string refusal) = shape switch
        {
            ADanglingLink => DanglingSdkRoot(),
            AnUnsearchableParent => SdkRootUnderALockedParent(),
            _ => (Path.Combine(_tree.Root, new string('s', 300)), "cannot be inspected (lstat failed with errno 36: File name too long)"),
        };

        BuildSandboxException refused = Assert.Throws<BuildSandboxException>(() => Arguments(plan, _tree.Request(sdk, _dotnet), _tree.RunDirectory));

        Assert.Contains($"the SDK root {sdk} {refusal}", refused.Message, StringComparison.Ordinal);
        Assert.Contains("install the SDK under the read-only $HOME, or under directories the sandboxed code cannot rename (#1421)", refused.Message, StringComparison.Ordinal);
    }

    private (string Sdk, string Refusal) DanglingSdkRoot()
    {
        string sdk = Directory.CreateSymbolicLink(Path.Combine(_tree.Root, "dangling-sdk"), Path.Combine(_tree.Root, "no-such-sdk")).FullName;
        return (sdk, "is not a directory the gate can pin");
    }

    private (string Sdk, string Refusal) SdkRootUnderALockedParent()
    {
        string locked = Directory.CreateDirectory(Path.Combine(_tree.Root, "locked")).FullName;
        string sdk = Directory.CreateDirectory(Path.Combine(locked, "sdk")).FullName;
        _locked = locked;
        File.SetUnixFileMode(locked, UnixFileMode.None);
        Assert.SkipWhen(Directory.Exists(sdk), "this account searches a directory of mode 000, so nothing is unreadable");
        return (sdk, "cannot be inspected (lstat failed with errno 13: Permission denied)");
    }

    // The index of the first --bind or --ro-bind after `after`, or the list's length when there is none.
    private static int FirstBindAfter(List<string> list, int after)
        => Enumerable.Range(after + 1, list.Count - after - 1).Where(index => list[index] is "--bind" or "--ro-bind").DefaultIfEmpty(list.Count).First();

    // The plan's arguments for a run whose temp root and TMPDIR are `tempRoot`, with a run directory under the tree.
    private List<string> ArgumentsWithRunTempRoot(string plan, string tempRoot)
    {
        string runDirectory = Directory.CreateDirectory(Path.Combine(_tree.Root, "run")).FullName;
        return Arguments(plan, _tree.Request(_netCore, _dotnet, tempRoot: tempRoot, runTempRoot: tempRoot), runDirectory);
    }

    private List<string> Arguments(string plan, BuildRequest request, string runDirectory)
    {
        RestoreHome home = new(_tree.Home, []);
        BuildSandbox sandbox = plan is TheBuild
            ? BuildSandboxPlan.For(request, runDirectory, Bubblewrap, home)
            : BuildSandboxPlan.ForRestore(request, runDirectory, Bubblewrap, AnyRestoreNetwork.Programs, home);
        return [.. BuildSandboxArguments.Build(sandbox, _tree.Repository, "/usr/bin/dotnet", ["build"])];
    }

    private static void RequireLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
}
