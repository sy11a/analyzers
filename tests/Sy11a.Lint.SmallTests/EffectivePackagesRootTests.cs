using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The run's EFFECTIVE packages root (#962 review, M-3): the root the run's own consumers read. The host's answer
/// (TrustRoots.PackagesRoot) stays what NUGET_PACKAGES or `dotnet nuget locals` spelled; the effective root is the same
/// path until the restore sandbox's .nuget throwaway covered the host's root - the default ~/.nuget/packages layout on a
/// cold or partial host. The restore then wrote the run's packages into the throwaway, so the post-restore closure check,
/// the build sandbox and the report-time reads of what the build loaded all follow the throwaway's spelling. These rows
/// pin the member and the one translation the report-time reads use.
/// </summary>
public sealed class EffectivePackagesRootTests
{
    // The host's answer and the root the run reads: the same path until a throwaway covers it.
    private const string HostPackages = "/host/packages";

    private const string HostDotnet = "/host/dotnet";

    // The throwaway's spelling of the same root: the packages the restore wrote live there.
    private const string ThrowawayPackages = "/run/restore-home/.nuget/packages";

    [Fact]
    public void TheEffectivePackagesRoot_DefaultsToTheHostAnswer()
    {
        TrustRoots trust = new(HostPackages, HostDotnet, sdkVersion: null, "/repo");

        Assert.Equal(HostPackages, trust.EffectivePackagesRoot);
    }

    // The one stamp (BuildSandboxStage.StampEffectivePackagesRoot): the host's answer is carried over unchanged, and the
    // trust roots the run already had are not touched.
    [Fact]
    public void TheStamp_KeepsTheHostAnswerAndSetsTheEffectiveRoot()
    {
        TrustRoots trust = new(HostPackages, HostDotnet, sdkVersion: null, "/repo");

        TrustRoots stamped = trust.WithEffectivePackagesRoot(ThrowawayPackages);

        Assert.Equal(HostPackages, stamped.PackagesRoot);
        Assert.Equal(ThrowawayPackages, stamped.EffectivePackagesRoot);
        Assert.Equal(HostPackages, trust.EffectivePackagesRoot);
    }

    // The translation the report-time reads use (PackageLocation's hash read and PackageSignatureTrust's dll read): a
    // path under the host's root keeps its relative tail under the effective root, so the bytes that are read are the ones
    // the restore actually wrote.
    [Fact]
    public void ASpellingUnderThePackagesRoot_KeepsItsTailUnderTheEffectiveRoot()
    {
        TrustRoots trust = new(HostPackages, HostDotnet, sdkVersion: null, "/repo");
        TrustRoots stamped = trust.WithEffectivePackagesRoot(ThrowawayPackages);

        Assert.Equal(
            "/run/restore-home/.nuget/packages/xunit.analyzers/1.3.0/analyzers/dotnet/cs/xunit.analyzers.dll",
            stamped.ToEffectivePackagesRootSpelling("/host/packages/xunit.analyzers/1.3.0/analyzers/dotnet/cs/xunit.analyzers.dll"));
    }

    // A path that is not under the host's packages root is returned unchanged: the run's own files are not packages.
    [Fact]
    public void APathOutsideThePackagesRoot_IsReturnedUnchanged()
    {
        TrustRoots trust = new(HostPackages, HostDotnet, sdkVersion: null, "/repo");
        TrustRoots stamped = trust.WithEffectivePackagesRoot(ThrowawayPackages);

        Assert.Equal("/host/dotnet/sdk/10.0.106/dotnet.dll", stamped.ToEffectivePackagesRootSpelling("/host/dotnet/sdk/10.0.106/dotnet.dll"));
    }

    // The warm case: the two roots are the same path, so nothing is translated and every consumer reads where it always did.
    [Fact]
    public void TheWarmCase_TranslatesNothing()
    {
        TrustRoots trust = new(HostPackages, HostDotnet, sdkVersion: null, "/repo");

        Assert.Equal(
            "/host/packages/xunit.analyzers/1.3.0/analyzers/dotnet/cs/xunit.analyzers.dll",
            trust.ToEffectivePackagesRootSpelling("/host/packages/xunit.analyzers/1.3.0/analyzers/dotnet/cs/xunit.analyzers.dll"));
    }
}
