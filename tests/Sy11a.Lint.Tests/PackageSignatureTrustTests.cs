using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// A package in the packages root is a trusted analyzer source when its .nupkg carries a valid Microsoft author signature
/// and the analyzer dll is byte-identical to the signed one. The packages are copies of the real, signed .nupkg files in
/// the machine's NuGet cache (the tests are skipped when the cache does not hold them); the unsigned and tampered ones
/// are built from those copies. How verify is run is in <see cref="PackageSignatureVerifyTests"/>, what the trust does not
/// cover in <see cref="PackageSignatureScopeTests"/>.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class PackageSignatureTrustTests : IDisposable
{
    private readonly SignedPackageRepo _packages = new();

    public void Dispose() => _packages.Dispose();

    // ---- a Microsoft author signature makes the package a trusted analyzer source ----

    [Fact]
    public async Task MicrosoftSignedPackage_IsTrustedAsync()
    {
        RealPackage package = RealPackages.RequireReal(RealPackages.MicrosoftIds, "Microsoft");
        string dotnet = RealPackages.RealDotnet();
        string dll = await _packages.InstallAsync(package);

        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(dotnet, dll);

        Assert.True(cache.IsTrustedAnalyzer(dll), cache.DescribeUntrusted(dll, "not evaluated"));
    }

    [Fact]
    public async Task UnsignedCopyOfTheSamePackage_IsRefusedAsync()
    {
        RealPackage package = RealPackages.RequireReal(RealPackages.MicrosoftIds, "Microsoft");
        string dotnet = RealPackages.RealDotnet();
        string dll = await _packages.InstallAsync(package);
        RealPackages.RemoveEntry(_packages.InstalledNupkg(package), ".signature.p7s");

        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(dotnet, dll);

        Assert.Equal($"(package {package.Id} {package.Version}: no author signature)", SignedPackageRepo.ReasonOf(cache, dll));
    }

    // M-3 (#962 review): the evaluation reads the nupkg and the analyzer dll at the run's EFFECTIVE packages root:
    // when the restore's .nuget throwaway covered the host's root, the bytes live at the throwaway's spelling and the
    // host root is empty of them by construction, while the build records the host spelling. The dll is trusted only
    // when both reads follow the effective spelling: the nupkg is found there, and its signed bytes match the dll read
    // at the translated spelling.
    [Fact]
    public async Task APackageWhoseBytesAreOnlyAtTheEffectivePackagesRoot_IsVerifiedFromThereAsync()
    {
        RealPackage package = RealPackages.RequireReal(RealPackages.MicrosoftIds, "Microsoft");
        string dotnet = RealPackages.RealDotnet();
        string effective = Path.Combine(_packages.Scratch, "restore-home", ".nuget", "packages");
        string folder = Path.Combine(effective, package.Id, package.Version);
        _ = Directory.CreateDirectory(folder);
        File.Copy(package.Nupkg, Path.Combine(folder, $"{package.Id}.{package.Version}.nupkg"), overwrite: true);
        await RealPackages.ExtractAnalyzerAsync(package, Path.Combine(folder, package.EntryPath));

        // What the build records: the host spelling, where no package is.
        string dll = Path.Combine(_packages.Repo.PackagesRoot, package.Id, package.Version, package.EntryPath);
        Assert.False(File.Exists(dll));
        _packages.Repo.Trust = _packages.Repo.Trust.WithEffectivePackagesRoot(effective);

        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(dotnet, dll);

        Assert.True(cache.IsTrustedAnalyzer(dll), cache.DescribeUntrusted(dll, "not evaluated"));
    }

    [Fact]
    public async Task OnDiskDllChangedAfterTheExtraction_IsRefusedAsDifferingFromTheSignedPackageAsync()
    {
        RealPackage package = RealPackages.RequireReal(RealPackages.MicrosoftIds, "Microsoft");
        string dotnet = RealPackages.RealDotnet();
        string dll = await _packages.InstallAsync(package);
        await RealPackages.TamperAsync(dll);

        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(dotnet, dll);

        Assert.Equal($"(package {package.Id} {package.Version}: dll differs from the signed package)", SignedPackageRepo.ReasonOf(cache, dll));
    }

    // #1340: the id and version come from the folder path, the signature covers the nuspec. An unaltered, validly signed
    // nupkg filed under another package's id or version is that other package only by its path, so it is refused. A null
    // `id` or `version` keeps the signed package's own.
    [Theory]
    [InlineData(null, "99.0.0")]
    [InlineData("some.other.package", null)]
    public async Task SignedPackageFiledUnderAnotherIdOrVersion_IsRefusedAsDifferingFromTheSignedPackageAsync(string? id, string? version)
    {
        RealPackage signed = RealPackages.RequireReal(RealPackages.MicrosoftIds, "Microsoft");
        RealPackage filed = signed with { Id = id ?? signed.Id, Version = version ?? signed.Version };

        string? refusal = await _packages.RefusalOfInstalledAsync(filed);

        Assert.Equal($"(package {filed.Id} {filed.Version}: id or version differs from the signed package)", refusal);
    }

    [Fact]
    public async Task RepackagedNupkgWithATamperedDll_IsRefusedAsync()
    {
        RealPackage package = RealPackages.RequireReal(RealPackages.MicrosoftIds, "Microsoft");
        string dotnet = RealPackages.RealDotnet();
        string dll = await _packages.InstallAsync(package);
        await RealPackages.TamperAsync(dll);
        await RealPackages.ReplaceEntryAsync(_packages.InstalledNupkg(package), package.EntryPath, await File.ReadAllBytesAsync(dll, TestContext.Current.CancellationToken));

        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(dotnet, dll);

        string reason = SignedPackageRepo.ReasonOf(cache, dll)!;
        Assert.StartsWith($"(package {package.Id} {package.Version}: signature invalid", reason, StringComparison.Ordinal);
    }

    // ---- the chain half of the identity check (verify is the signature check) ----

    private static void AssertLinkedToTheRealRootWithABadLeafSignature(X509Certificate2Collection extra, X509Certificate2 forged)
    {
        using X509Chain chain = new();
        chain.ChainPolicy.ExtraStore.AddRange(extra);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        _ = chain.Build(forged);
        Assert.True(chain.ChainElements.Count >= 3, $"the forged leaf chains through {chain.ChainElements.Count} certificates");
        Assert.StartsWith("552F7BDC", Convert.ToHexString(SHA256.HashData(chain.ChainElements[^1].Certificate.RawData)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(X509ChainStatusFlags.NotSignatureValid, chain.ChainElements[0].ChainElementStatus.Select(s => s.Status));
    }

    [Fact]
    public async Task ForgedLeafWithMicrosoftSubjectAndTheRealIntermediate_DoesNotChainToThePinnedRootAsync()
    {
        RealPackage package = RealPackages.RequireReal(RealPackages.MicrosoftIds, "Microsoft");
        byte[] p7s = await RealPackages.ReadSignatureAsync(package);

        SignedCms cms = new();
        cms.Decode(p7s);
        X509Certificate2 realLeaf = cms.SignerInfos[0].Certificate!;
        X509Certificate2Collection extra = [];
        foreach (X509Certificate2 certificate in cms.Certificates)
        {
            if (certificate.Thumbprint != realLeaf.Thumbprint)
            {
                _ = extra.Add(certificate);
            }
        }

        // The control: the real leaf chains to the pinned root with these very certificates.
        Assert.SkipWhen(extra.Count < 2, "the signature in the NuGet cache does not carry the intermediate and the root; the machine prerequisite is missing.");
        Assert.Null(PackageSignatureTrust.ChainsToPinnedRoot(cms.Certificates, realLeaf));

        // A leaf with the real subject and issuer, signed by a throwaway key rather than the intermediate's.
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new(realLeaf.SubjectName, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        X509Extension? authorityKeyId = realLeaf.Extensions["2.5.29.35"];
        if (authorityKeyId is not null)
        {
            request.CertificateExtensions.Add(authorityKeyId);
        }

        using RSA issuerKey = RSA.Create(2048);
        byte[] serial = [1, 2, 3, 4, 5, 6, 7, 8];
        using X509Certificate2 forged = request.Create(realLeaf.IssuerName, X509SignatureGenerator.CreateForRSA(issuerKey, RSASignaturePadding.Pkcs1),
            new DateTimeOffset(realLeaf.NotBefore), new DateTimeOffset(realLeaf.NotAfter), serial);

        // Show that .NET links the forged leaf to the real intermediate and root, and flags only its signature: the status
        // check in ChainsToPinnedRoot is then what refuses it, not a missing link.
        AssertLinkedToTheRealRootWithABadLeafSignature(extra, forged);

        string? refusal = PackageSignatureTrust.ChainsToPinnedRoot(extra, forged);

        Assert.NotNull(refusal);
        Assert.StartsWith("author is not Microsoft", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RepositorySignedOnlyPackage_HasNoAuthorSignatureAsync()
    {
        RealPackage? meziantou = RealPackages.FindReal("meziantou.analyzer");
        Assert.SkipWhen(meziantou is null, $"the NuGet cache {RealPackages.NuGetCache()} holds no meziantou.analyzer package; the machine prerequisite is missing.");
        string dotnet = RealPackages.RealDotnet();
        string dll = await _packages.InstallAsync(meziantou);

        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(dotnet, dll);

        Assert.Equal($"(package {meziantou.Id} {meziantou.Version}: no author signature)", SignedPackageRepo.ReasonOf(cache, dll));
    }

    [Fact]
    public async Task PackageSignedByAnotherAuthor_IsNotMicrosoftAsync()
    {
        RealPackage? xunit = RealPackages.FindReal("xunit.analyzers");
        Assert.SkipWhen(xunit is null, $"the NuGet cache {RealPackages.NuGetCache()} holds no signed xunit.analyzers package; the machine prerequisite is missing.");
        string dotnet = RealPackages.RealDotnet();
        string dll = await _packages.InstallAsync(xunit!);

        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(dotnet, dll);

        string reason = SignedPackageRepo.ReasonOf(cache, dll)!;
        Assert.StartsWith($"(package {xunit!.Id} {xunit.Version}: author is not Microsoft (author certificate '", reason, StringComparison.Ordinal);
        Assert.DoesNotContain("CN=Microsoft Corporation", reason, StringComparison.Ordinal);
    }
}
