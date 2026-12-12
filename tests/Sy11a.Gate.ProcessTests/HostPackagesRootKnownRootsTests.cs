using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1513 (531e050d4): <see cref="HostPackagesRoot.KnownRoots"/>, the NuGet packages roots a run knows for a local gate tool's
/// store (GateToolDirectories.LocalStoreFolder), raw and in this order: the plan's own root, the process's NUGET_PACKAGES, then
/// NuGet's default <c>&lt;home&gt;/.nuget/packages</c> under the plan's home, or under the process's profile when the plan has
/// none (null or empty). The rows read NUGET_PACKAGES and the profile from the process, never set them, so they hold whatever
/// the run's environment is. Vacuity: every row fails on 71fe48d49, where the method does not exist (compile level).
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class HostPackagesRootKnownRootsTests
{
    // The own root, then NUGET_PACKAGES as the process has it, then the default root under the plan's home, which wins over the
    // process's profile.
    [Theory]
    [InlineData("/r/nuget")]
    [InlineData(null)]
    public void WithAHome_TheDefaultRootLiesUnderThePlansHome(string? ownRoot)
    {
        IReadOnlyList<string?> roots = HostPackagesRoot.KnownRoots(ownRoot, "/r/home");

        Assert.Equal([ownRoot, Environment.GetEnvironmentVariable("NUGET_PACKAGES"), "/r/home/.nuget/packages"], roots, StringComparer.Ordinal);
        Assert.NotEqual(ProfileDefaultRoot(), roots[2], StringComparer.Ordinal);
    }

    // With no home (null or empty), the default root lies under the process's profile (none when it has no profile).
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void WithNoHome_TheDefaultRootLiesUnderTheProcesssProfile(string? home)
    {
        IReadOnlyList<string?> roots = HostPackagesRoot.KnownRoots("/r/nuget", home);

        Assert.Equal(["/r/nuget", Environment.GetEnvironmentVariable("NUGET_PACKAGES"), ProfileDefaultRoot()], roots, StringComparer.Ordinal);
    }

    // `<profile>/.nuget/packages` of the process, or null with no profile.
    private static string? ProfileDefaultRoot()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return profile.Length > 0 ? Path.Combine(profile, ".nuget", "packages") : null;
    }
}
