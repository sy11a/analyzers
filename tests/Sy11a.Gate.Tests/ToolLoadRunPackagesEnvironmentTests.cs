namespace Sy11a.Gate.Tests;

// #1369 S4-2a: ToolLoadRun.PackagesEnvironment, the restore's and the load's NuGet pair in one place (ToolRestoreRun and the
// load child both take it): exactly NUGET_PACKAGES, the run's packages folder the restore wrote, then NUGET_FALLBACK_PACKAGES,
// the host's packages root; no packages (off the sandboxed platform) give no variables. Vacuity: the rows do not compile on
// c17649e6c (ToolLoadRun is missing).
public sealed class ToolLoadRunPackagesEnvironmentTests
{
    [Fact]
    public void PackagesEnvironment_IsExactlyTheNuGetPair_TheRunFolderFirst()
    {
        ToolPackages packages = new("/var/lib/sy11a/run-packages", "/home/someone/.nuget/packages");
        KeyValuePair<string, string>[] expected =
        [
            new("NUGET_PACKAGES", "/var/lib/sy11a/run-packages"),
            new("NUGET_FALLBACK_PACKAGES", "/home/someone/.nuget/packages"),
        ];

        IReadOnlyList<KeyValuePair<string, string>> environment = ToolLoadRun.PackagesEnvironment(packages);

        Assert.Equal(expected, environment);
    }

    [Fact]
    public void PackagesEnvironment_WithoutPackages_IsEmpty() => Assert.Empty(ToolLoadRun.PackagesEnvironment(packages: null));
}
