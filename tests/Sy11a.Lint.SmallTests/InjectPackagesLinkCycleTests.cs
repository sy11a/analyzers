using Sy11a.Gate;
using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The two package-directory checks of InjectPackages (#815): a packages root or a package directory spelled through a link
/// cycle cannot be resolved, so the check refuses it with SY-TRUST and never compares the spelling.
/// </summary>
public sealed class InjectPackagesLinkCycleTests : IDisposable
{
    private const string NotThePinnedVersion = "1.0.0";

    private static readonly PolicyPackage _package = new("meziantou.analyzer", NotThePinnedVersion);

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-injectpkg-cycle-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // _root/a and _root/b link to each other; the returned real packages root has the package directory inside.
    private (string Root, string RealPackageDirectory, string CyclicRoot, string CyclicPackageDirectory) Layout()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        string root = Path.Combine(_root, "packages");
        string packageDirectory = Directory.CreateDirectory(Path.Combine(root, "meziantou.analyzer", NotThePinnedVersion)).FullName;
        _ = LinkCycle.In(_root);
        string cyclicRoot = Path.Combine(_root, "a", "packages");
        return (root, packageDirectory, cyclicRoot, Path.Combine(cyclicRoot, "meziantou.analyzer", NotThePinnedVersion));
    }

    private static bool Check(bool verifyShape, string root, string packageDirectory, List<ToolProblem> problems)
    {
        return verifyShape
            ? InjectPackages.VerifySourceShape(_package, root, packageDirectory, problems)
            : InjectPackages.RefuseForeignPackageDir(_package, root, packageDirectory, problems);
    }

    // Mixed rows have one real side; the both-cyclic rows spell root and directory through the same cycle, so only an
    // unresolvable path being refused (not compared as spelled) keeps them out.
    [Theory]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void ARootOrAPackageDirectoryInALinkCycle_IsASyTrustProblem(bool verifyShape, bool cyclicRoot, bool cyclicDirectory)
    {
        (string root, string packageDirectory, string cyclicRootPath, string cyclicPackageDirectory) = Layout();
        List<ToolProblem> problems = [];

        bool accepted = Check(verifyShape, cyclicRoot ? cyclicRootPath : root, cyclicDirectory ? cyclicPackageDirectory : packageDirectory, problems);

        Assert.False(accepted);
        Assert.Equal("SY-TRUST", Assert.Single(problems).Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARealPackageDirectoryUnderTheRoot_IsAccepted(bool verifyShape)
    {
        (string root, string packageDirectory, _, _) = Layout();
        List<ToolProblem> problems = [];

        Assert.True(Check(verifyShape, root, packageDirectory, problems));
        Assert.Empty(problems);
    }

    // #1221: the paths of the SY-TRUST messages come from the build, so a line break or a backtick is escaped in them.
    [Fact]
    public void AnUnresolvablePathWithALineBreakAndABacktick_IsReportedEscaped()
    {
        (_, string packageDirectory, _, _) = Layout();
        string cyclicRoot = Path.Combine(_root, "a", "pack\n`ages");
        List<ToolProblem> problems = [];

        Assert.False(InjectPackages.VerifySourceShape(_package, cyclicRoot, packageDirectory, problems));

        ToolProblem problem = Assert.Single(problems);
        Assert.EndsWith("against the trust packages root " + Path.Combine(_root, "a", "pack\\u000A\\u0060ages"), problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', problem.Message);
        Assert.DoesNotContain('`', problem.Message);
    }

    [Fact]
    public void APackageDirectoryOutsideThePinnedLocationWithALineBreakAndABacktick_IsReportedEscaped()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a line break is not valid in a Windows file name");
        (string root, _, _, _) = Layout();
        string odd = Directory.CreateDirectory(Path.Combine(root, "meziantou.analyzer", "1.0.0\n`x")).FullName;
        List<ToolProblem> problems = [];

        Assert.False(InjectPackages.VerifySourceShape(_package, root, odd, problems));

        ToolProblem problem = Assert.Single(problems);
        Assert.Contains("package directory " + Path.Combine(root, "meziantou.analyzer", "1.0.0\\u000A\\u0060x") + " is not the pinned location", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', problem.Message);
        Assert.DoesNotContain('`', problem.Message);
    }
}
