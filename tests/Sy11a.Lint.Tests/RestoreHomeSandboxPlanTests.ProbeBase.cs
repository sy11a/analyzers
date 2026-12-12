using Sy11a.Gate;

namespace Sy11a.Lint.Tests;

/// <summary>
/// D-8 (#1220): the restore's packages root outside $HOME is bound writable, so it must not be, or contain, a private base
/// root of the gate's own probe chain. The gate's cache root lies outside $HOME here (XDG_CACHE_HOME elsewhere), the case the
/// home-only chain check never saw. The rows set XDG_CACHE_HOME for the process, inside the class's serial collection.
/// </summary>
public sealed partial class RestoreHomeSandboxPlanTests
{
    [Theory]
    [InlineData("")]
    [InlineData("cache")]
    public void APackagesRootOutsideTheHomeHoldingTheGatesCacheRoot_IsRefusedByTheRestorePlan(string cacheBelowPackages)
    {
        string packages = Directory.CreateDirectory(Path.Combine(_root, "outside-packages")).FullName;
        string cache = Directory.CreateDirectory(Path.Combine(packages, cacheBelowPackages)).FullName;
        RestoreHome home = new(_home, []);
        using EnvironmentScope scope = new(("XDG_CACHE_HOME", cache), ("XDG_RUNTIME_DIR", null));

        BuildSandboxException restore = RefuseRestore(Request(packages), home);

        AssertMentions(restore, packages, "a private base root of the gate's own probe chain", "the restore sandbox", "NUGET_PACKAGES");
    }

    // The control: the cache root outside $HOME but beside the packages root - the packages root stays writable.
    [Fact]
    public void APackagesRootOutsideTheHomeBesideTheGatesCacheRoot_StaysWritableInTheRestore()
    {
        string packages = Directory.CreateDirectory(Path.Combine(_root, "outside-packages")).FullName;
        string cache = Directory.CreateDirectory(Path.Combine(_root, "outside-cache")).FullName;
        RestoreHome home = new(_home, []);
        using EnvironmentScope scope = new(("XDG_CACHE_HOME", cache), ("XDG_RUNTIME_DIR", null));

        BuildSandbox restore = PlanRestore(Request(packages), home);

        Assert.Contains(packages, restore.WritablePaths, StringComparer.Ordinal);
    }
}
