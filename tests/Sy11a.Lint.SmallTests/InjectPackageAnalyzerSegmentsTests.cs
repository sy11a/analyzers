using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// <see cref="PackageLocation.TryGetInjectPackageAnalyzerSegments"/> (0006 R-023, #1351/#1352): a path counts as one of THE inject
/// package's analyzer dlls only when the run verified it, exactly one resolved package carries the id at the gate's own version,
/// that package lies at <c>&lt;tempRoot&gt;/policy/&lt;id&gt;/&lt;version&gt;</c>, and the dll is one of its own and lies below it.
/// The segments below the package directory come back only on success.
/// </summary>
public sealed class InjectPackageAnalyzerSegmentsTests : IDisposable
{
    private const string Cfg = "sy11a.inject.globalconfig";
    private const string OtherId = "meziantou.analyzer";
    private const string OtherVersion = "3.0.291";

    private readonly InjectLayout _layout = new();
    private readonly ResolvedPackage _sy11a;
    private readonly ResolvedPackage _other;

    public InjectPackageAnalyzerSegmentsTests()
    {
        _sy11a = _layout.AddSy11aPackage();
        _other = _layout.AddPackage(OtherId, OtherVersion, ["analyzers/dotnet/cs/Meziantou.Analyzer.dll"], ["buildTransitive/Meziantou.props"]);
    }

    public void Dispose() => _layout.Dispose();

    private string PolicyDll => _sy11a.AnalyzerDlls[0];

    private InjectPolicy Snapshot(IReadOnlyList<ResolvedPackage>? packages = null) =>
        _layout.Policy(Path.Combine(_layout.TempRoot, Cfg), "unused", packages);

    private (bool Found, string[]? Below) Segments(InjectPolicy? inject, string path, string packageId = InjectLayout.Sy11aId, string version = InjectLayout.Sy11aVersion)
    {
        bool found = PackageLocation.TryGetInjectPackageAnalyzerSegments(_layout.Repository, path, inject, packageId, version, out string[]? below);
        return (found, below);
    }

    private void AssertFound(InjectPolicy inject, string path, string dllName, string packageId = InjectLayout.Sy11aId, string version = InjectLayout.Sy11aVersion)
    {
        (bool found, string[]? below) = Segments(inject, path, packageId, version);
        Assert.True(found);
        Assert.NotNull(below);
        Assert.Equal(["analyzers", "dotnet", "cs", dllName], below);
    }

    private void AssertRefused(InjectPolicy? inject, string path, string packageId = InjectLayout.Sy11aId, string version = InjectLayout.Sy11aVersion)
    {
        (bool found, string[]? below) = Segments(inject, path, packageId, version);
        Assert.False(found);
        Assert.Null(below);
    }

    // ---- the true path ----

    [Theory]
    [InlineData(0, "Sy11a.Analyzers.Policy.dll")]
    [InlineData(1, "Sy11a.Metrics.dll")]
    public void AVerifiedDllOfThePackage_ReturnsItsSegmentsBelowThePackageDirectory(int index, string dllName) =>
        AssertFound(Snapshot(), _sy11a.AnalyzerDlls[index], dllName);

    [Fact]
    public void TheIdAndVersion_MatchCaseInsensitively() =>
        AssertFound(Snapshot(), PolicyDll, "Sy11a.Analyzers.Policy.dll", "SY11A.Analyzers", InjectLayout.Sy11aVersion);

    [Fact]
    public void APrereleaseVersion_MatchesCaseInsensitively()
    {
        ResolvedPackage pre = _layout.AddPackage("pre.package", "2.0.0-RC.1", ["analyzers/dotnet/cs/Pre.dll"], []);

        AssertFound(Snapshot(), pre.AnalyzerDlls[0], "Pre.dll", "pre.package", "2.0.0-rc.1");
    }

    [Fact]
    public void APackageDirectoryWhoseNameDiffersOnlyInCase_IsThePackagesDirectory()
    {
        ResolvedPackage upper = InjectLayout.Lay(_layout.PolicyRoot, "Upper.Package", "4.0.0", ["analyzers/dotnet/cs/Upper.dll"], []) with
        {
            Package = new PolicyPackage("upper.package", "4.0.0"),
        };

        AssertFound(Snapshot([upper]), upper.AnalyzerDlls[0], "Upper.dll", "upper.package", "4.0.0");
    }

    [Fact]
    public void TheOtherPackagesDll_IsFoundUnderItsOwnId() =>
        AssertFound(Snapshot(), _other.AnalyzerDlls[0], "Meziantou.Analyzer.dll", OtherId, OtherVersion);

    // ---- the first guards ----

    [Fact]
    public void WithoutAnInjectPolicy_NothingIsFound() => AssertRefused(inject: null, PolicyDll);

    [Fact]
    public void AnEmptyPackageId_IsRefused() => AssertRefused(Snapshot(), PolicyDll, packageId: string.Empty);

    [Fact]
    public void AnEmptyVersion_IsRefused() => AssertRefused(Snapshot(), PolicyDll, version: string.Empty);

    [Fact]
    public void ARunWithoutPackages_IsRefused() => AssertRefused(Snapshot([]), PolicyDll);

    [Fact]
    public void AFileOfThePackageThatIsNotAVerifiedAnalyzer_IsRefused() =>
        AssertRefused(Snapshot(), _sy11a.BuildTransitiveFiles[0]);

    [Fact]
    public void ADllAddedBesideTheVerifiedOnesAfterTheSnapshot_IsRefused()
    {
        InjectPolicy inject = Snapshot();
        string added = Path.Combine(Path.GetDirectoryName(PolicyDll)!, "Added.dll");
        File.WriteAllText(added, "added");

        AssertRefused(inject, added);
    }

    [Fact]
    public void AVerifiedDllWhoseBytesChangedAfterTheSnapshot_IsRefused()
    {
        InjectPolicy inject = Snapshot();
        File.WriteAllText(PolicyDll, "swapped");

        AssertRefused(inject, PolicyDll);
    }

    [Fact]
    public void TheSameLayoutOutsideTheRun_IsRefused()
    {
        ResolvedPackage copy = InjectLayout.Lay(Path.Combine(_layout.Base, "elsewhere"), InjectLayout.Sy11aId, InjectLayout.Sy11aVersion, InjectLayout.Sy11aAnalyzerDlls, InjectLayout.Sy11aBuildTransitive);

        AssertRefused(Snapshot(), copy.AnalyzerDlls[0]);
    }

    [Fact]
    public void TheSameLayoutInsideTheRepository_IsRefused_EvenWhenTheRunListsIt()
    {
        ResolvedPackage inRepository = InjectLayout.Lay(Path.Combine(_layout.Repository, "policy"), InjectLayout.Sy11aId, InjectLayout.Sy11aVersion, InjectLayout.Sy11aAnalyzerDlls, InjectLayout.Sy11aBuildTransitive);
        InjectPolicy inject = _layout.Policy(Path.Combine(_layout.TempRoot, Cfg), "unused", [inRepository], tempRoot: _layout.Repository);

        AssertRefused(inject, inRepository.AnalyzerDlls[0]);
    }

    [Fact]
    public void APathWithAParentSegment_IsRefused()
    {
        string spelled = Path.Combine(_sy11a.PackageDirectory, "analyzers", "dotnet", "..", "dotnet", "cs", "Sy11a.Analyzers.Policy.dll");

        AssertRefused(Snapshot(), spelled);
    }

    // ---- the one package at the gate's pin ----

    [Fact]
    public void AnIdNoResolvedPackageCarries_IsRefused() => AssertRefused(Snapshot(), PolicyDll, packageId: "absent.package");

    [Fact]
    public void TwoResolvedPackagesWithTheId_AreAmbiguous_AndRefused()
    {
        _ = _layout.AddPackage(InjectLayout.Sy11aId, "9.9.9", InjectLayout.Sy11aAnalyzerDlls, []);

        AssertRefused(Snapshot(), PolicyDll);
    }

    [Theory]
    [InlineData("9.9.9")]
    [InlineData("1.2.3-other")]
    [InlineData("1.2")]
    public void AVersionOtherThanTheGatesPin_IsRefused(string version) => AssertRefused(Snapshot(), PolicyDll, version: version);

    // ---- the package directory: exactly <tempRoot>/policy/<id>/<version> ----

    [Fact]
    public void APackageDirectoryOneLevelDeeperUnderThePolicyRoot_IsRefused()
    {
        ResolvedPackage nested = InjectLayout.Lay(Path.Combine(_layout.PolicyRoot, "nested"), InjectLayout.Sy11aId, InjectLayout.Sy11aVersion, InjectLayout.Sy11aAnalyzerDlls, []);

        AssertRefused(Snapshot([nested]), nested.AnalyzerDlls[0]);
    }

    [Fact]
    public void APackageDirectoryBesideThePolicyRoot_IsRefused()
    {
        ResolvedPackage beside = InjectLayout.Lay(Path.Combine(_layout.TempRoot, "not-policy"), InjectLayout.Sy11aId, InjectLayout.Sy11aVersion, InjectLayout.Sy11aAnalyzerDlls, []);

        AssertRefused(Snapshot([beside]), beside.AnalyzerDlls[0]);
    }

    [Fact]
    public void APackageDirectoryNamedForAnotherId_IsRefused()
    {
        ResolvedPackage renamed = InjectLayout.Lay(_layout.PolicyRoot, "renamed.package", InjectLayout.Sy11aVersion, InjectLayout.Sy11aAnalyzerDlls, []) with
        {
            Package = new PolicyPackage(InjectLayout.Sy11aId, InjectLayout.Sy11aVersion),
        };

        AssertRefused(Snapshot([renamed]), renamed.AnalyzerDlls[0]);
    }

    [Fact]
    public void APackageDirectoryNamedForAnotherVersion_IsRefused()
    {
        ResolvedPackage misversioned = InjectLayout.Lay(_layout.PolicyRoot, InjectLayout.Sy11aId, "7.7.7", InjectLayout.Sy11aAnalyzerDlls, []) with
        {
            Package = new PolicyPackage(InjectLayout.Sy11aId, InjectLayout.Sy11aVersion),
        };

        AssertRefused(Snapshot([misversioned]), misversioned.AnalyzerDlls[0]);
    }

    [Fact]
    public void APackageDirectoryOutsideTheRun_IsRefused_EvenWhenItsDllsAreTheRunsVerifiedOnes()
    {
        string outside = Directory.CreateDirectory(Path.Combine(_layout.Base, "outside", InjectLayout.Sy11aId, InjectLayout.Sy11aVersion)).FullName;
        ResolvedPackage moved = _sy11a with { PackageDirectory = outside };

        AssertRefused(Snapshot([moved]), PolicyDll);
    }

    [Fact]
    public void AMissingPackageDirectory_IsRefused()
    {
        ResolvedPackage missing = _sy11a with { PackageDirectory = Path.Combine(_layout.Base, "gone", InjectLayout.Sy11aId, InjectLayout.Sy11aVersion) };

        AssertRefused(Snapshot([missing]), PolicyDll);
    }

    // ---- the dll: one of THAT package's own, below its directory ----

    [Fact]
    public void AnotherPackagesVerifiedDll_IsNotOneOfThisPackagesDlls()
    {
        AssertRefused(Snapshot(), _other.AnalyzerDlls[0]);
        Assert.True(Segments(Snapshot(), PolicyDll).Found, "control: the package's own dll is found");
    }

    [Fact]
    public void ADllThePackageListsButThatLiesUnderAnotherPackage_IsRefused()
    {
        ResolvedPackage claiming = _sy11a with { AnalyzerDlls = [.. _sy11a.AnalyzerDlls, _other.AnalyzerDlls[0]] };

        AssertRefused(Snapshot([claiming, _other]), _other.AnalyzerDlls[0]);
        Assert.True(Segments(Snapshot([claiming, _other]), PolicyDll).Found, "control: the package's own dll is found");
    }
}
