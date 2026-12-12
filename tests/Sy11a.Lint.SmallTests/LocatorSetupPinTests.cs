using System.Reflection;
using Microsoft.Build.Locator;
using Sy11a.Gate.MsbuildEvidence;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// Which SDK the binlog replay registers (#467 item 3): with a pinned SDK version the instance whose MSBuild folder name equals the
/// pin, never just the first one under the trusted root; without a pin the first one. The selection is private to the replay and
/// is reached by reflection over hand-built locator instances; nothing is registered.
/// </summary>
public sealed class LocatorSetupPinTests
{
    private const string InstallRoot = "/d";

    private static VisualStudioInstance Sdk(string folder, string version, string? suffix = "")
    {
        ConstructorInfo ctor = typeof(VisualStudioInstance)
            .GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
            .Single(c => c.GetParameters().Length is 4);
        string path = "/d/sdk/" + folder + suffix;
        return (VisualStudioInstance)ctor.Invoke([".NET Core SDK", path, Version.Parse(version), DiscoveryType.DotNetSdk]);
    }

    private static object? Invoke(VisualStudioInstance[] candidates, string? sdkVersion)
    {
        Type setup = typeof(Replayer).Assembly.GetType("Sy11a.Gate.MsbuildEvidence.LocatorSetup", throwOnError: true)!;
        MethodInfo method = setup.GetMethod("SelectInstance", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.NotNull(method);
        return method.Invoke(null, [candidates, InstallRoot, sdkVersion]);
    }

    private static VisualStudioInstance Select(VisualStudioInstance[] candidates, string? sdkVersion)
        => Assert.IsType<VisualStudioInstance>(Invoke(candidates, sdkVersion));

    private static BinlogReplaySetupException Refusal(VisualStudioInstance[] candidates, string? sdkVersion)
    {
        TargetInvocationException ex = Assert.Throws<TargetInvocationException>(() => Invoke(candidates, sdkVersion));
        return Assert.IsType<BinlogReplaySetupException>(ex.InnerException);
    }

    [Fact]
    public void WithoutAPin_TheFirstCandidateIsTaken()
    {
        VisualStudioInstance first = Sdk("9.0.115", "9.0.115");

        Assert.Same(first, Select([first, Sdk("10.0.106", "10.0.106")], sdkVersion: null));
    }

    [Fact]
    public void WithoutAPinAndNoCandidate_TheSetupIsRefused()
    {
        BinlogReplaySetupException ex = Refusal([], sdkVersion: null);

        Assert.Contains("msbuild mode needs an installed .NET SDK", ex.Message, StringComparison.Ordinal);
        Assert.Contains(InstallRoot, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APin_SelectsTheCandidateWhoseFolderNameMatchesNotTheFirst()
    {
        VisualStudioInstance pinned = Sdk("10.0.106", "10.0.106");

        Assert.Same(pinned, Select([Sdk("9.0.115", "9.0.115"), pinned], "10.0.106"));
    }

    // VisualStudioInstance.Version drops the prerelease tag, so two SDKs can share it; only the folder name tells them apart.
    [Fact]
    public void APrereleasePin_IsMatchedOnTheFolderNameNotOnTheVersion()
    {
        VisualStudioInstance release = Sdk("10.0.100", "10.0.100");
        VisualStudioInstance preview = Sdk("10.0.100-preview.7.25380.108", "10.0.100");

        Assert.Same(preview, Select([release, preview], "10.0.100-preview.7.25380.108"));
        Assert.Same(release, Select([preview, release], "10.0.100"));
    }

    [Fact]
    public void AnMsBuildPathWithATrailingSeparator_StillMatchesOnItsFolderName()
    {
        VisualStudioInstance pinned = Sdk("10.0.106", "10.0.106", "/");

        Assert.Same(pinned, Select([Sdk("9.0.115", "9.0.115"), pinned], "10.0.106"));
    }

    [Theory]
    [InlineData("10.0.100-RC.1")]
    [InlineData("10.0")]
    [InlineData("10.0.10")]
    [InlineData("sdk")]
    [InlineData("")]
    public void APinThatNoFolderNameEqualsExactly_IsRefusedByName(string pin)
    {
        VisualStudioInstance[] candidates = [Sdk("10.0.100-rc.1", "10.0.100"), Sdk("10.0.106", "10.0.106")];

        BinlogReplaySetupException ex = Refusal(candidates, pin);

        Assert.Contains($"pinned to SDK {pin} ", ex.Message, StringComparison.Ordinal);
        Assert.Contains($"no installed SDK under {InstallRoot} matched", ex.Message, StringComparison.Ordinal);
        Assert.Contains("('10.0.100-rc.1', '10.0.106')", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APinWithNoCandidateAtAll_IsRefusedNamingNone()
    {
        BinlogReplaySetupException ex = Refusal([], "10.0.106");

        Assert.Contains("pinned to SDK 10.0.106", ex.Message, StringComparison.Ordinal);
        Assert.Contains("(none)", ex.Message, StringComparison.Ordinal);
    }
}
