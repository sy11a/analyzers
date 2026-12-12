using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The plan's guard that keeps the build working directory off the real $HOME (<c>RequireWorkingDirectoryOutsideTheRealHome</c>,
/// #1023), driven through <c>For</c> and <c>ForRestore</c>: a working directory under the real $HOME, as written or once its
/// links are resolved, is refused unless it lies inside the run directory (the repository case returns earlier). No home checks
/// nothing; a working directory outside $HOME is allowed. Fixture directories only; the link rows are Linux only.
/// </summary>
public sealed class BuildSandboxPlanWorkingDirectoryHomeTests : IDisposable
{
    private const string Bubblewrap = "/usr/bin/bwrap";

    private readonly string _root;

    private readonly string _home;

    private readonly string _outside;

    private readonly string _runDir;

    // A real packages root outside the fixture home: the plan pins a packages root outside $HOME by its identity (#1417).
    private readonly string _packages;

    public BuildSandboxPlanWorkingDirectoryHomeTests()
    {
        _root = Directory.CreateTempSubdirectory("sy11a-wdhome-").FullName;
        _home = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;
        _outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        _runDir = Directory.CreateDirectory(Path.Combine(_home, "run")).FullName;
        _packages = Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // No $HOME bound: the plan has nothing to protect and the guard returns at once, even for a directory that would be refused.
    [Fact]
    public void ANullHome_AllowsAWorkingDirectoryUnderTheHomePath()
    {
        string workingDirectory = Path.Combine(_home, "bin");

        AssertAllowed(workingDirectory, home: null);
    }

    // Neither spelling is under $HOME: allowed.
    [Fact]
    public void AWorkingDirectoryOutsideTheHome_IsAllowed()
    {
        string workingDirectory = Directory.CreateDirectory(Path.Combine(_outside, "work")).FullName;

        AssertAllowed(workingDirectory, new RestoreHome(_home, []));
    }

    // A directory under $HOME that is neither the repository nor inside the run directory would make a real $HOME path writable.
    [Theory]
    [InlineData("bin")]
    [InlineData("run-other")]
    [InlineData("deep/er/bin")]
    public void AWorkingDirectoryUnderTheHomeButOutsideTheRunDirectory_IsRefused(string relative)
    {
        string workingDirectory = Path.Combine(_home, relative);

        AssertRefused(workingDirectory, new RestoreHome(_home, []));
    }

    // The run directory is a sanctioned writable place under $HOME: a directory inside it, as written, is allowed.
    [Theory]
    [InlineData("")]
    [InlineData("sub")]
    public void AWorkingDirectoryInsideTheRunDirectory_IsAllowed(string relative)
    {
        string workingDirectory = Path.Combine(_runDir, relative);

        AssertAllowed(workingDirectory, new RestoreHome(_home, []));
    }

    // The link rows compare the REAL spelling too: a link outside $HOME that points under it is refused.
    [Fact]
    public void AWorkingDirectoryLinkedFromOutsideIntoTheHome_IsRefused()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "real symlinks, Linux only");
        string target = Directory.CreateDirectory(Path.Combine(_home, "bin")).FullName;
        string workingDirectory = Link(Path.Combine(_outside, "to-home-bin"), target);

        AssertRefused(workingDirectory, new RestoreHome(_home, []));
    }

    // A directory spelled under $HOME is refused as written, even when its link leads out of $HOME.
    [Fact]
    public void AWorkingDirectoryLinkedFromTheHomeToOutside_IsRefusedAsWritten()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "real symlinks, Linux only");
        string workingDirectory = Link(Path.Combine(_home, "to-outside"), _outside);

        AssertRefused(workingDirectory, new RestoreHome(_home, []));
    }

    // A link that lands inside the run directory is allowed through its resolved spelling.
    [Fact]
    public void AWorkingDirectoryLinkedIntoTheRunDirectory_IsAllowed()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "real symlinks, Linux only");
        string target = Directory.CreateDirectory(Path.Combine(_runDir, "sub")).FullName;
        string workingDirectory = Link(Path.Combine(_outside, "to-run-sub"), target);

        AssertAllowed(workingDirectory, new RestoreHome(_home, []));
    }

    // A $HOME that is itself a link: the working directory spelled under the real home is caught through the resolved comparison.
    [Fact]
    public void AWorkingDirectoryUnderTheRealTargetOfALinkedHome_IsRefused()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "real symlinks, Linux only");
        string linkedHome = Link(Path.Combine(_outside, "home-link"), _home);
        string workingDirectory = Path.Combine(_home, "bin");

        AssertRefused(workingDirectory, new RestoreHome(linkedHome, []));
    }

    private static string Link(string linkPath, string target)
    {
        _ = Directory.CreateSymbolicLink(linkPath, target);
        return linkPath;
    }

    private void AssertAllowed(string workingDirectory, RestoreHome? home)
    {
        BuildRequest request = Request(workingDirectory);

        BuildSandbox build = BuildSandboxPlan.For(request, _runDir, Bubblewrap, home);
        BuildSandbox restore = BuildSandboxPlan.ForRestore(request, _runDir, Bubblewrap, AnyRestoreNetwork.Programs, home);

        Assert.Contains(workingDirectory, build.WritablePaths, StringComparer.Ordinal);
        Assert.Contains(workingDirectory, restore.WritablePaths, StringComparer.Ordinal);
    }

    private void AssertRefused(string workingDirectory, RestoreHome home)
    {
        BuildRequest request = Request(workingDirectory);

        BuildSandboxException build = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.For(request, _runDir, Bubblewrap, home));
        BuildSandboxException restore = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.ForRestore(request, _runDir, Bubblewrap, AnyRestoreNetwork.Programs, home));

        AssertMessage(build, workingDirectory, home.Home, "the build sandbox");
        AssertMessage(restore, workingDirectory, home.Home, "the restore sandbox");
    }

    private static void AssertMessage(BuildSandboxException exception, string workingDirectory, string home, string sandboxSubject)
    {
        Assert.Contains("the build working directory " + workingDirectory + " lies under $HOME (" + home + ")", exception.Message, StringComparison.Ordinal);
        Assert.Contains("neither inside the repository nor inside the run directory", exception.Message, StringComparison.Ordinal);
        Assert.Contains(sandboxSubject + " would make a real $HOME path writable", exception.Message, StringComparison.Ordinal);
        Assert.Contains("#1023", exception.Message, StringComparison.Ordinal);
    }

    private BuildRequest Request(string workingDirectory)
    {
        const string repo = "/work/repo";
        return BuildRequestBuilder.Full(
            repo,
            "/usr/share/dotnet/dotnet",
            new TrustRoots(_packages, "/usr/share/dotnet", sdkVersion: null, repo),
            target: repo + "/App.slnx",
            tempRoot: "/tmp/t",
            targetsPath: repo + "/bin/sy11a-lint.targets",
            workingDirectory: workingDirectory,
            selfPolicy: false,
            policy: null);
    }
}
