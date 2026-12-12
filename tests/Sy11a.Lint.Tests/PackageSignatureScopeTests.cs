using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// What the package signature trust covers: a signed package is a trusted analyzer next to a suppressor's own source, but
/// it is not a suppressor source itself and does not satisfy the policy; and only the exact analyzer layout under the
/// packages root is a candidate for it at all.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class PackageSignatureScopeTests : IDisposable
{
    private readonly SignedPackageRepo _packages = new();

    private TestRepo Repo => _packages.Repo;

    public void Dispose() => _packages.Dispose();

    // ---- what the trust is not ----

    private string? SuppressMessage(Func<TestRepo, IReadOnlyList<string>> analyzers)
    {
        string file = Repo.WriteSource("src/A.cs", "class A { }");
        _ = Repo.AddWith("Suppressed", "net10.0", p => p with { Analyzers = analyzers(Repo) },
            new Diag("CA1822", "warning", file, 3, 5, Suppressions: [DiagSuppression.Suppressor("MAS0001")]));
        return Repo.Build().Findings.SingleOrDefault(f => f.RuleId is "SY-SUPPRESS")?.Message;
    }

    [Fact]
    public async Task SignedPackageNextToTheSuppressorsOwnSource_DoesNotRefuseTheExemptionAsync()
    {
        (string dll, _) = await _packages.SignedProjectAsync();

        Assert.Null(SuppressMessage(r => [.. r.HealthyAnalyzers(), dll]));
    }

    [Fact]
    public async Task UnsignedCopyNextToTheSuppressorsOwnSource_RefusesTheExemptionNamingThePackageAndTheReasonAsync()
    {
        RealPackage package = RealPackages.RequireReal(RealPackages.MicrosoftIds, "Microsoft");
        string dotnet = RealPackages.RealDotnet();
        string dll = await _packages.InstallAsync(package);
        RealPackages.RemoveEntry(_packages.InstalledNupkg(package), ".signature.p7s");
        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(dotnet, dll);

        string? message = SuppressMessage(r => [.. r.HealthyAnalyzers(), dll]);

        string relative = "/" + Path.GetRelativePath(Repo.PackagesRoot, dll);
        Assert.Equal(
            $"CA1822 is suppressed by DiagnosticSuppressor MAS0001; exemption refused: the project loads an untrusted analyzer <{relative} {SignedPackageRepo.ReasonOf(cache, dll)}>",
            message);
        Assert.Contains($"(package {package.Id} {package.Version}: ", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SignedPackageAsTheOnlyAnalyzer_IsNotASuppressorSourceAsync()
    {
        (string dll, _) = await _packages.SignedProjectAsync();

        string? message = SuppressMessage(_ => [dll]);

        Assert.Equal("CA1822 is suppressed by DiagnosticSuppressor MAS0001; exemption refused: the suppressor's own source is not trusted", message);
    }

    [Fact]
    public async Task SignedPackageInPlaceOfAPolicyAnalyzer_DoesNotSatisfyThePolicyAsync()
    {
        (string dll, _) = await _packages.SignedProjectAsync();
        string[] withoutMeziantou = [.. Repo.HealthyAnalyzers().Where(a => !a.EndsWith("Meziantou.Analyzer.dll", StringComparison.Ordinal)), dll];
        _ = Repo.AddScanned("Policy", "net10.0", p => p with { ProjectPath = Repo.FullPath("src/Policy/Policy.csproj"), Analyzers = withoutMeziantou });
        Repo.SignatureTrust = await PackageSignatureTrust.EvaluateAsync(Repo.Trust, RealPackages.RealDotnet(), Repo.Projects, preTrustedAnalyzers: null, TestContext.Current.CancellationToken);

        Finding finding = Assert.Single(Repo.Build().Findings, f => f.RuleId is "SY-NOPOLICY" && f.Message.EndsWith(" for Policy", StringComparison.Ordinal));

        Assert.Equal("Meziantou.Analyzer.dll is not loaded from a trusted path for Policy", finding.Message);
    }

    [Fact]
    public async Task SignedPackageIsNotTrustedByThePathCheckThatGuardsThePolicyAsync()
    {
        (string dll, _) = await _packages.SignedProjectAsync();

        Assert.False(PackageLocation.IsTrustedAnalyzerPath(Repo.Trust, dll, Repo.Projects[0]));
        Assert.False(PackageLocation.IsTrustedOwnAnalyzerPath(Repo.Trust, Repo.Root, selfPolicy: false, TrackedFiles.Unavailable, Repo.Projects[0], dll, PackageLocation.OwnAnalyzer.Suppressor));
    }

    // ---- which paths are candidates at all ----

    [Theory]
    [InlineData("some.package/1.0.0/analyzers/dotnet/cs/Some.dll", true)]
    [InlineData("some.package/1.0.0-rc.1/analyzers/dotnet/roslyn4.4/cs/Some.dll", true)]
    [InlineData("some.package/1.0.0-RC.1/analyzers/dotnet/ROSLYN4.4/cs/Some.dll", true)]
    [InlineData("some.package/1.0.0/analyzers/dotnet/roslyn4/cs/Some.dll", false)]
    [InlineData("some.package/1.0.0/analyzers/dotnet/roslyn4.x/cs/Some.dll", false)]
    [InlineData("some.package/1.0.0-/analyzers/dotnet/cs/Some.dll", false)]
    [InlineData("some.package/1.0.0+build/analyzers/dotnet/cs/Some.dll", false)]
    [InlineData("some.package/1.0.0-rc_1/analyzers/dotnet/cs/Some.dll", false)]
    [InlineData("Some_Package-2.x/1.0.0/analyzers/dotnet/cs/Some.dll", true)]
    [InlineData("some.package/1.0.0/analyzers/dotnet/cs/Some.resources.dll", false)]
    [InlineData("some.package/1.0.0/analyzers/dotnet/cs/Some.exe", false)]
    [InlineData("some.package/1.0.0/analyzers/dotnet/cs/sub/Some.dll", false)]
    [InlineData("some.package/1.0.0/analyzers/dotnet/vb/Some.dll", false)]
    [InlineData("some.package/1.0.0/analyzers/dotnet/net8.0/cs/Some.dll", false)]
    [InlineData("some.package/1.0.0/analyzers/cs/Some.dll", false)]
    [InlineData("some.package/latest/analyzers/dotnet/cs/Some.dll", false)]
    [InlineData("some.package/1.0/analyzers/dotnet/cs/Some.dll", false)]
    [InlineData("some.package/1.0.0/build/analyzers/dotnet/cs/Some.dll", false)]
    public void CandidateShape_IsTheExactAnalyzerLayoutUnderThePackagesRoot(string relative, bool candidate)
    {
        string path = Path.Combine(Repo.PackagesRoot, relative);

        Assert.Equal(candidate, PackageSignatureTrust.TryGetCandidate(Repo.Trust, path, out _));
    }

    [Fact]
    public void CandidateInTheRepository_IsNeverACandidate() =>
        Assert.False(PackageSignatureTrust.TryGetCandidate(Repo.Trust, Repo.FullPath("some.package/1.0.0/analyzers/dotnet/cs/Some.dll"), out _));

    [Fact]
    public void CandidateWithADotDotSegment_IsNeverACandidate()
    {
        string path = Repo.PackagesRoot + "/some.package/1.0.0/../1.0.0/analyzers/dotnet/cs/Some.dll";

        Assert.False(PackageSignatureTrust.TryGetCandidate(Repo.Trust, path, out _));
    }

    [Fact]
    public void CandidateWithAVeryLongPackageIdAndVersion_IsDecidedWithoutThrowing()
    {
        string longId = new('a', 100_000);
        string longVersion = "1.0.0-" + new string('1', 100_000) + "!";

        Assert.True(PackageSignatureTrust.TryGetCandidate(Repo.Trust, Path.Combine(Repo.PackagesRoot, longId, "1.0.0", "analyzers", "dotnet", "cs", "Some.dll"), out _));
        Assert.False(PackageSignatureTrust.TryGetCandidate(Repo.Trust, Path.Combine(Repo.PackagesRoot, "some.package", longVersion, "analyzers", "dotnet", "cs", "Some.dll"), out _));
    }
}
