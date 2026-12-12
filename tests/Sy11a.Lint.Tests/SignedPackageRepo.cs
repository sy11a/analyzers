using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// A test repository whose packages root receives copies of real packages, and the lint's per-run signature evaluation over
/// a project that loads their analyzer dlls. Owns a scratch directory for fake dotnets.
/// </summary>
internal sealed class SignedPackageRepo : IDisposable
{
    public TestRepo Repo { get; } = new() { Catalog = TestRepo.CatalogOf(("CA1822", "error")) };

    public string Scratch { get; } = Directory.CreateTempSubdirectory("sy11a-signature-").FullName;

    public void Dispose()
    {
        Repo.Dispose();
        Directory.Delete(Scratch, recursive: true);
    }

    private string PackageFolder(RealPackage package) => Path.Combine(Repo.PackagesRoot, package.Id, package.Version);

    public string InstalledNupkg(RealPackage package) => Path.Combine(PackageFolder(package), $"{package.Id}.{package.Version}.nupkg");

    // Copies the real nupkg into the test packages root and extracts the analyzer dll next to it, as NuGet restore does.
    public async Task<string> InstallAsync(RealPackage package)
    {
        _ = Directory.CreateDirectory(PackageFolder(package));
        File.Copy(package.Nupkg, InstalledNupkg(package), overwrite: true);

        string dll = Path.Combine(PackageFolder(package), package.EntryPath);
        await RealPackages.ExtractAnalyzerAsync(package, dll);
        return dll;
    }

    // An analyzer dll of the made-up package some.package 1.0.0; returns the package folder and the dll.
    public async Task<(string Folder, string Dll)> WriteSomePackageDllAsync()
    {
        string folder = Path.Combine(Repo.PackagesRoot, "some.package", "1.0.0");
        string dll = Path.Combine(folder, "analyzers", "dotnet", "cs", "Some.dll");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
        await File.WriteAllTextAsync(dll, "x", TestContext.Current.CancellationToken);
        return (folder, dll);
    }

    // Runs the lint's per-run evaluation over a project that loads the dlls; the cache is what the report builder consults.
    public async Task<PackageSignatureTrust.Cache> EvaluateAsync(string dotnet, params string[] analyzers)
    {
        _ = Repo.AddWith("App", "net10.0", p => p with { Analyzers = [.. analyzers] });
        PackageSignatureTrust.Cache cache = await PackageSignatureTrust.EvaluateAsync(Repo.Trust, dotnet, Repo.Projects, preTrustedAnalyzers: null, TestContext.Current.CancellationToken);
        Repo.SignatureTrust = cache;
        return cache;
    }

    // A Microsoft-signed package installed and evaluated with the real dotnet.
    public async Task<(string Dll, RealPackage Package)> SignedProjectAsync()
    {
        RealPackage package = RealPackages.RequireReal(RealPackages.MicrosoftIds, "Microsoft");
        string dotnet = RealPackages.RealDotnet();
        string dll = await InstallAsync(package);
        _ = await EvaluateAsync(dotnet, dll);
        return (dll, package);
    }

    // The package installed and evaluated with the real dotnet: the reason the cache holds for its dll, or null when trusted.
    public async Task<string?> RefusalOfInstalledAsync(RealPackage package)
    {
        string dotnet = RealPackages.RealDotnet();
        string dll = await InstallAsync(package);
        return ReasonOf(await EvaluateAsync(dotnet, dll), dll);
    }

    // The reason the cache holds for the dll, or null when the dll is trusted.
    public static string? ReasonOf(PackageSignatureTrust.Cache cache, string dll)
    {
        if (cache.IsTrustedAnalyzer(dll))
        {
            return null;
        }

        const string Marker = "(package ";
        string described = cache.DescribeUntrusted(dll, "<not evaluated>");
        Assert.DoesNotContain("<not evaluated>", described, StringComparison.Ordinal);
        int start = described.IndexOf(Marker, StringComparison.Ordinal);
        Assert.True(start >= 0, described);
        return described[start..];
    }
}
