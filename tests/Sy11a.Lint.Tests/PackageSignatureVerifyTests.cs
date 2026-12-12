using System.Runtime.Versioning;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// How the lint runs `dotnet nuget verify` for the packages in the packages root: once per package per run, what its exit
/// code means, and the package folders and trust roots for which no process is started at all.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class PackageSignatureVerifyTests : IDisposable
{
    private readonly SignedPackageRepo _packages = new();

    public void Dispose() => _packages.Dispose();

    // ---- one verify per package per run ----

    // A Microsoft-signed package and a repository-signed one (no author signature) installed, and the real dotnet behind a
    // wrapper that writes one line per verify into the log: the nupkg copy it was handed.
    private async Task<(string Microsoft, string Refused, RealPackage RefusedPackage, string Wrapper, string Log)> TwoRealPackagesAsync()
    {
        RealPackage microsoft = RealPackages.RequireReal(RealPackages.MicrosoftIds, "Microsoft");
        RealPackage? meziantou = RealPackages.FindReal("meziantou.analyzer");
        Assert.SkipWhen(meziantou is null, $"the NuGet cache {RealPackages.NuGetCache()} holds no meziantou.analyzer package; the machine prerequisite is missing.");
        string realDotnet = RealPackages.RealDotnet();
        string log = Path.Combine(_packages.Scratch, "verifications");
        string wrapper = FakeDotnets.Install(_packages.Scratch, $"echo \"$4\" >> '{log}'\nexec '{realDotnet}' \"$@\"");
        string trusted = await _packages.InstallAsync(microsoft);
        string refused = await _packages.InstallAsync(meziantou);
        return (trusted, refused, meziantou, wrapper, log);
    }

    [Fact]
    public async Task EachPackageIsVerifiedOncePerRunHoweverManyDllsAndProjectsLoadItAsync()
    {
        (string first, string second, _, string wrapper, string counter) = await TwoRealPackagesAsync();

        _ = _packages.Repo.AddWith("Other", "net10.0", p => p with { Analyzers = [first, second] });
        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(wrapper, first, second, first);

        Assert.Equal(2, (await File.ReadAllLinesAsync(counter, TestContext.Current.CancellationToken)).Length);
        Assert.True(cache.IsTrustedAnalyzer(first));
        Assert.False(cache.IsTrustedAnalyzer(second));
    }

    // #1368 C4a: the verifies of a run's packages run at once; each package keeps its own verdict, and both are verified,
    // each from a copy of its own.
    [Fact]
    public async Task ARefusedPackageBesideATrustedOne_KeepsItsOwnVerdictAndBothAreVerifiedAsync()
    {
        (string trusted, string refused, RealPackage refusedPackage, string wrapper, string log) = await TwoRealPackagesAsync();

        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(wrapper, refused, trusted);

        string[] copies = await File.ReadAllLinesAsync(log, TestContext.Current.CancellationToken);
        Assert.Equal(2, copies.Distinct(StringComparer.Ordinal).Count());
        Assert.Null(SignedPackageRepo.ReasonOf(cache, trusted));
        Assert.Equal($"(package {refusedPackage.Id} {refusedPackage.Version}: no author signature)", SignedPackageRepo.ReasonOf(cache, refused));
        Assert.Null(cache.GateProblem());
        Assert.False(cache.HasNoVerdict(refused));
    }

    [Fact]
    public async Task VerifyThatExitsNonZeroWithoutASignatureAnswer_IsTheGateFailureWithItsFirstLineAsync()
    {
        (string folder, string dll) = await _packages.WriteSomePackageDllAsync();
        // A nupkg with a signature entry, so verify actually runs (a package without one is refused before any process starts).
        await RealPackages.WriteSignatureOnlyAsync(Path.Combine(folder, "some.package.1.0.0.nupkg"), [1, 2, 3]);

        string fake = FakeDotnets.Install(_packages.Scratch, "echo boom >&2\necho more >&2\nexit 3");

        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(fake, dll);

        // #1064: NuGet said nothing about the signature, so this is the tool's failure and not a verdict.
        Assert.Equal("(package some.package 1.0.0: the signature verification could not run: dotnet nuget verify exited 3: boom)", SignedPackageRepo.ReasonOf(cache, dll));
        Assert.Equal("SY-TRUST", cache.GateProblem()?.Id);
    }

    [Fact]
    public async Task VerifyThatExitsZeroOnAFileWithoutASignatureEntry_HasNoAuthorSignatureAsync()
    {
        (string folder, string dll) = await _packages.WriteSomePackageDllAsync();
        await File.WriteAllTextAsync(Path.Combine(folder, "some.package.1.0.0.nupkg"), "not a zip", TestContext.Current.CancellationToken);
        string fake = FakeDotnets.Install(_packages.Scratch, "exit 0");

        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(fake, dll);

        Assert.Equal("(package some.package 1.0.0: no author signature)", SignedPackageRepo.ReasonOf(cache, dll));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("two")]
    [InlineData("misnamed")]
    public async Task PackageFolderWithoutExactlyOneMatchingNupkg_HasNoAuthorSignatureAsync(string layout)
    {
        (string folder, string dll) = await _packages.WriteSomePackageDllAsync();
        string[] nupkgs = layout switch
        {
            "two" => ["some.package.1.0.0.nupkg", "other.nupkg"],
            "misnamed" => ["Some.Package.1.0.0.nupkg"],
            _ => [],
        };
        foreach (string name in nupkgs)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, name), "x", TestContext.Current.CancellationToken);
        }

        // These layouts are refused before any process starts; the dotnet is never run.
        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync("/nonexistent/dotnet", dll);

        Assert.Equal("(package some.package 1.0.0: no author signature)", SignedPackageRepo.ReasonOf(cache, dll));
    }

    [Fact]
    public async Task WithoutValidTrustRoots_NoProcessIsStartedAndNothingIsTrustedAsync()
    {
        string dll = Path.Combine(_packages.Repo.PackagesRoot, "some.package", "1.0.0", "analyzers", "dotnet", "cs", "Some.dll");
        _ = _packages.Repo.AddWith("App", "net10.0", p => p with { Analyzers = [dll] });

        PackageSignatureTrust.Cache cache = await PackageSignatureTrust.EvaluateAsync(
            new TrustRoots(string.Empty, string.Empty, sdkVersion: null), "/nonexistent/dotnet", _packages.Repo.Projects, preTrustedAnalyzers: null, TestContext.Current.CancellationToken);

        Assert.False(cache.IsTrustedAnalyzer(dll));
    }
}
