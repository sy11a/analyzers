using System.Runtime.Versioning;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The <c>$HOME</c> plan of the restore sandbox of a tool whose later steps read the restore's output on the host (#1369, the S2
/// test round's MAJOR, <see cref="ToolRestoreHome"/>): an EMPTY per-run throwaway under <c>&lt;run&gt;/restore-home</c> for
/// <c>~/.dotnet</c> always, and for <c>~/.nuget</c> only when it is cold (no <c>~/.nuget/NuGet/NuGet.Config</c>), each with
/// its mount point created in the home. A link at either path (warm or cold), a destination that is not a directory, a
/// writable root at or inside a destination and a throwaway root that already exists are refused before anything is created.
/// A read-only root under <c>~/.dotnet</c> gets its mount point inside the throwaway; one at <c>~/.dotnet</c> itself (or above
/// it) takes the throwaway's place. Every row works on a fixture home and run directory of its own; the real <c>$HOME</c> is
/// never read. Real file system, Linux only (decision 0009).
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class ToolRestoreHomeTests : IDisposable
{
    private const string Reference = "(decision 0009, #962, #1369)";

    private readonly TempDirectory _temp = new();

    private readonly string _home;

    private readonly string _run;

    public ToolRestoreHomeTests()
    {
        _home = Directory.CreateDirectory(_temp.Combine("home")).FullName;
        _run = Directory.CreateDirectory(_temp.Combine("run")).FullName;
    }

    public void Dispose() => _temp.Dispose();

    private string Dotnet => Path.Combine(_home, ".dotnet");

    private string NuGet => Path.Combine(_home, ".nuget");

    private string ThrowawayRoot => Path.Combine(_run, "restore-home");

    private string DotnetThrowaway => Throwaway(".dotnet");

    private string NuGetThrowaway => Throwaway(".nuget");

    // The throwaway of the home directory `name` (".dotnet" or ".nuget") under the throwaway root.
    private string Throwaway(string name) => Path.Combine(ThrowawayRoot, name);

    private static void SkipUnlessLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the restore sandbox is Linux only (decision 0009)");

    // A warm ~/.nuget: the user NuGet.Config NuGet writes on its first read of its settings.
    private void WarmNuGet() => _ = _temp.WriteFile("home/.nuget/NuGet/NuGet.Config", "<configuration />\n");

    private RestoreHome Prepare(IReadOnlyList<string>? readOnlyPaths = null, IReadOnlyList<string>? writablePaths = null)
        => ToolRestoreHome.Prepare(_home, _run, readOnlyPaths ?? [], writablePaths ?? []);

    private BuildSandboxException Refused(IReadOnlyList<string>? readOnlyPaths = null, IReadOnlyList<string>? writablePaths = null)
        => Assert.Throws<BuildSandboxException>(() => Prepare(readOnlyPaths, writablePaths));

    private static List<string> Tree(string root)
        => [.. Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(root, p)).Order(StringComparer.Ordinal)];

    // A refused plan leaves the home as it was and the run directory without a throwaway tree.
    private void AssertNothingCreated(List<string> homeBefore)
    {
        Assert.Equal(homeBefore, Tree(_home));
        Assert.False(Directory.Exists(ThrowawayRoot) || File.Exists(ThrowawayRoot), "a throwaway tree was created for a refused plan");
    }

    // A warm ~/.nuget stays the read-only real directory; ~/.dotnet gets its throwaway all the same, even with the sentinels
    // of an SDK present (another SDK version's sentinel would still be missing), and the throwaway is empty, never seeded.
    [Fact]
    public void AWarmNuGet_GetsNoThrowaway_AndTheDotnetDirectoryGetsAnEmptyOne()
    {
        SkipUnlessLinux();
        WarmNuGet();
        _ = _temp.WriteFile("home/.dotnet/11.0.100.dotnetFirstUseSentinel", string.Empty);

        RestoreHome home = Prepare();

        Assert.Equal(_home, home.Home);
        Assert.Equal(ThrowawayRoot, home.ThrowawayRoot);
        Assert.Equal([new ThrowawayBind(DotnetThrowaway, Dotnet)], home.ThrowawayBinds);
        Assert.True(Directory.Exists(DotnetThrowaway));
        Assert.Empty(Directory.EnumerateFileSystemEntries(DotnetThrowaway));
        Assert.False(Directory.Exists(NuGetThrowaway), "a warm ~/.nuget got a throwaway");
        Assert.Equal(new RestoreHome(_home, home.ThrowawayBinds, ThrowawayRoot: ThrowawayRoot), home);
    }

    // A cold home (nothing at all under it) gets both throwaways, and both mount points are created empty in the home.
    [Fact]
    public void AColdHome_GetsBothThrowaways_AndTheirMountPointsInTheHome()
    {
        SkipUnlessLinux();

        RestoreHome home = Prepare();

        Assert.Equal(ThrowawayRoot, home.ThrowawayRoot);
        Assert.Equal([new ThrowawayBind(DotnetThrowaway, Dotnet), new ThrowawayBind(NuGetThrowaway, NuGet)], home.ThrowawayBinds);
        Assert.Equal([".dotnet", ".nuget"], Tree(_home));
        Assert.Equal([".dotnet", ".nuget"], Tree(ThrowawayRoot));
    }

    // A ~/.nuget that holds packages but no NuGet.Config is cold: the throwaway covers it.
    [Fact]
    public void ANuGetWithPackagesButNoConfig_IsCold()
    {
        SkipUnlessLinux();
        _ = Directory.CreateDirectory(Path.Combine(NuGet, "packages"));

        RestoreHome home = Prepare();

        Assert.Contains(new ThrowawayBind(NuGetThrowaway, NuGet), home.ThrowawayBinds);
        Assert.Empty(Directory.EnumerateFileSystemEntries(NuGetThrowaway));
    }

    // A link (to a real directory, or dangling) at ~/.dotnet or ~/.nuget, with ~/.nuget warm (through the link, for the
    // ~/.nuget row) or cold: refused naming the path, nothing created in the home, the run directory or the link's target.
    [Theory]
    [InlineData(".dotnet", true, false)]
    [InlineData(".dotnet", false, false)]
    [InlineData(".dotnet", false, true)]
    [InlineData(".nuget", true, false)]
    [InlineData(".nuget", false, false)]
    [InlineData(".nuget", false, true)]
    public void ALinkAtAHomePath_IsRefusedWarmOrCold_AndNothingIsCreated(string name, bool warm, bool dangling)
    {
        SkipUnlessLinux();
        string target = dangling ? _temp.Combine("not-there") : Directory.CreateDirectory(_temp.Combine("elsewhere")).FullName;
        if (warm && name is ".nuget")
        {
            _ = _temp.WriteFile("elsewhere/NuGet/NuGet.Config", "<configuration />\n");
        }
        else if (warm)
        {
            WarmNuGet();
        }

        string link = Path.Combine(_home, name);
        _ = Directory.CreateSymbolicLink(link, target);
        List<string> homeBefore = Tree(_home);
        List<string>? targetBefore = dangling ? null : Tree(target);

        BuildSandboxException refusal = Refused();

        Assert.Equal(
            $"the restore sandbox's home path {link} is a link; bwrap would mount a throwaway where it points, and the restore could write its target {Reference}",
            refusal.Message);
        AssertNothingCreated(homeBefore);
        if (targetBefore is null)
        {
            Assert.False(Directory.Exists(target) || File.Exists(target), "the dangling link's target was created");
        }
        else
        {
            Assert.Equal(targetBefore, Tree(target));
        }
    }

    // A link at ~/.nuget is refused even when ~/.dotnet would be fine: the refusal comes before the ~/.dotnet throwaway too.
    [Fact]
    public void ALinkAtTheNuGetPath_LeavesNoDotnetThrowawayBehind()
    {
        SkipUnlessLinux();
        _ = Directory.CreateSymbolicLink(NuGet, Directory.CreateDirectory(_temp.Combine("elsewhere")).FullName);

        _ = Refused();

        Assert.False(Directory.Exists(Dotnet), "the ~/.dotnet mount point was created for a refused plan");
        Assert.False(Directory.Exists(ThrowawayRoot));
    }

    // A regular file where a throwaway's mount point belongs: refused naming it, the file untouched, and the other path's
    // mount point (created first in the plan's order for the ~/.nuget row) not created either.
    [Theory]
    [InlineData(".dotnet")]
    [InlineData(".nuget")]
    public void ARegularFileAtADestination_IsRefused_AndNothingIsCreated(string name)
    {
        SkipUnlessLinux();
        string file = _temp.WriteFile("home/" + name, "not a directory");
        List<string> homeBefore = Tree(_home);

        BuildSandboxException refusal = Refused();

        Assert.Equal($"the restore sandbox's throwaway destination {file} exists but is not a directory {Reference}", refusal.Message);
        AssertNothingCreated(homeBefore);
        Assert.Equal("not a directory", File.ReadAllText(file));
    }

    // A writable root of the plan that is a throwaway destination or lies inside one (a cold ~/.nuget for the ~/.nuget rows):
    // the throwaway would cover it, so the plan is refused naming both, with nothing created.
    [Theory]
    [InlineData(".dotnet")]
    [InlineData(".dotnet/tools/cache")]
    [InlineData(".nuget")]
    [InlineData(".nuget/packages")]
    public void AWritableRootAtOrInsideADestination_IsRefused_AndNothingIsCreated(string relative)
    {
        SkipUnlessLinux();
        string writable = Path.Combine(_home, relative);
        string destination = Path.Combine(_home, relative.Split('/')[0]);
        List<string> homeBefore = Tree(_home);

        BuildSandboxException refusal = Refused(writablePaths: [_temp.Combine("repo"), writable]);

        Assert.Equal(
            $"the restore sandbox's writable root {writable} lies inside the throwaway destination {destination}; the throwaway would cover it and the host would never see what the restore wrote there {Reference}",
            refusal.Message);
        AssertNothingCreated(homeBefore);
    }

    // A warm ~/.nuget gets no throwaway, so a writable root inside it is not this plan's refusal.
    [Fact]
    public void AWritableRootInsideAWarmNuGet_IsNotRefusedHere()
    {
        SkipUnlessLinux();
        WarmNuGet();

        RestoreHome home = Prepare(writablePaths: [Path.Combine(NuGet, "packages")]);

        Assert.Equal([new ThrowawayBind(DotnetThrowaway, Dotnet)], home.ThrowawayBinds);
    }

    // A writable root that only shares a name prefix with a destination (~/.dotnet-tools) is outside it.
    [Fact]
    public void AWritableRootBesideADestination_IsNotRefused()
    {
        SkipUnlessLinux();
        WarmNuGet();

        RestoreHome home = Prepare(writablePaths: [Path.Combine(_home, ".dotnet-tools")]);

        _ = Assert.Single(home.ThrowawayBinds);
    }

    // A throwaway root that already exists - a directory (even an empty one) or a file - is refused: the tree is created once
    // per run, never reused; the home gains no mount point.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnExistingThrowawayRoot_IsRefused_AndTheHomeGainsNoMountPoint(bool asDirectory)
    {
        SkipUnlessLinux();
        if (asDirectory)
        {
            _ = Directory.CreateDirectory(ThrowawayRoot);
        }
        else
        {
            File.WriteAllText(ThrowawayRoot, "planted");
        }

        List<string> homeBefore = Tree(_home);

        BuildSandboxException refusal = Refused();

        Assert.Equal(
            $"the restore sandbox's throwaway root {ThrowawayRoot} already exists; the throwaway tree is created once per run and dies with it {Reference}",
            refusal.Message);
        Assert.Equal(homeBefore, Tree(_home));
        Assert.Equal(asDirectory, Directory.Exists(ThrowawayRoot));
        string[] expected = asDirectory ? [] : ["planted"];
        string[] left = asDirectory ? [.. Directory.EnumerateFileSystemEntries(ThrowawayRoot)] : File.ReadAllLines(ThrowawayRoot);
        Assert.Equal(expected, left);
    }

    // An SDK installed under ~/.dotnet: its read-only bind, mounted after the throwaway, finds its mount point inside it.
    [Fact]
    public void AnSdkUnderTheDotnetDirectory_GetsItsMountPointInsideTheThrowaway()
    {
        SkipUnlessLinux();
        WarmNuGet();
        string sdk = Directory.CreateDirectory(Path.Combine(Dotnet, "sdks", "11.0")).FullName;

        RestoreHome home = Prepare(readOnlyPaths: [sdk]);

        Assert.Equal([new ThrowawayBind(DotnetThrowaway, Dotnet)], home.ThrowawayBinds);
        Assert.Equal(["sdks", Path.Combine("sdks", "11.0")], Tree(DotnetThrowaway));
    }

    // An SDK at ~/.dotnet itself, or a read-only root above it: the throwaway would cover the SDK, so ~/.dotnet keeps none;
    // with ~/.nuget warm the plan has no throwaway at all and creates no throwaway root.
    [Theory]
    [InlineData(".dotnet")]
    [InlineData("")]
    public void AReadOnlyRootAtOrAboveTheDotnetDirectory_TakesTheThrowawaysPlace(string relative)
    {
        SkipUnlessLinux();
        WarmNuGet();
        string sdk = Directory.CreateDirectory(Path.Combine(_home, relative)).FullName;

        RestoreHome home = Prepare(readOnlyPaths: [Path.TrimEndingDirectorySeparator(sdk)]);

        Assert.Equal(new RestoreHome(_home, home.ThrowawayBinds), home);
        Assert.Empty(home.ThrowawayBinds);
        Assert.False(Directory.Exists(ThrowawayRoot), "a throwaway root was created for a plan without a throwaway");
    }

    // An SDK at ~/.dotnet with ~/.nuget cold: ~/.nuget alone gets its throwaway.
    [Fact]
    public void AnSdkAtTheDotnetDirectory_WithAColdNuGet_LeavesTheNuGetThrowawayAlone()
    {
        SkipUnlessLinux();
        _ = Directory.CreateDirectory(Dotnet);

        RestoreHome home = Prepare(readOnlyPaths: [Dotnet]);

        Assert.Equal([new ThrowawayBind(NuGetThrowaway, NuGet)], home.ThrowawayBinds);
        Assert.False(Directory.Exists(DotnetThrowaway));
    }

    // A read-only root under ~/.nuget whose mount point inside the throwaway cannot be created (a name longer than the file
    // system allows) fails the ~/.nuget throwaway after the ~/.dotnet one was made: the refusal names ~/.nuget, and the mount
    // points this call created in the home (still empty) are removed again, so a cold home is left as it was.
    [Fact]
    public void AThrowawayThatFailsPartWay_RemovesTheMountPointsItCreated()
    {
        SkipUnlessLinux();
        List<string> homeBefore = Tree(_home);

        BuildSandboxException refusal = Refused(readOnlyPaths: [UncreatableUnderNuGet()]);

        Assert.StartsWith($"the restore sandbox's throwaway for {NuGet} cannot be created: ", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(homeBefore, Tree(_home));
        Assert.False(Directory.Exists(Dotnet), "the ~/.dotnet mount point the call created was left behind");
    }

    // The same failure with a ~/.dotnet that existed before the call (empty, as a mount point left by an earlier run): it is
    // not this call's, so it stays.
    [Fact]
    public void AThrowawayThatFailsPartWay_KeepsAMountPointThatExistedBefore()
    {
        SkipUnlessLinux();
        _ = Directory.CreateDirectory(Dotnet);

        _ = Refused(readOnlyPaths: [UncreatableUnderNuGet()]);

        Assert.Equal([".dotnet"], Tree(_home));
    }

    private string UncreatableUnderNuGet() => Path.Combine(NuGet, new string('n', 300));

    [Fact]
    public void ABlankHomeOrRunDirectory_IsAnArgumentError()
    {
        _ = Assert.ThrowsAny<ArgumentException>(() => ToolRestoreHome.Prepare(" ", _run, [], []));
        _ = Assert.ThrowsAny<ArgumentException>(() => ToolRestoreHome.Prepare(_home, " ", [], []));
    }
}
