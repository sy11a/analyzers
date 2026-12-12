using System.Runtime.Versioning;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The signature trust over paths that cannot be resolved (#815): an analyzer dll or a packages root spelled through a link
/// cycle is no candidate, the package evaluation refuses an unresolvable packages root, and the per-run cache never
/// trusts such a dll and never throws on it.
/// </summary>
public sealed class PackageSignatureTrustLinkCycleTests : IDisposable
{
    private const string Relative = "analyzers/dotnet/cs/X.dll";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-sigcycle-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Repository => Path.Combine(_root, "repo");

    private string RealPackagesRoot => Path.Combine(_root, "packages");

    private string CyclicPackagesRoot => Path.Combine(_root, "a", "packages");

    private static string DllIn(string packagesRoot) => Path.Combine(packagesRoot, "some.package", "1.0.0", Relative);

    private TrustRoots TrustWith(string packagesRoot) => new(packagesRoot, Path.Combine(_root, "dotnet"), "10.0.0", Repository);

    // _root/a and _root/b link to each other; the repository and the real packages root exist.
    private void Layout()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        _ = Directory.CreateDirectory(Repository);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(DllIn(RealPackagesRoot))!);
        File.WriteAllText(DllIn(RealPackagesRoot), "x");
        _ = LinkCycle.In(_root);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public void TryGetCandidate_ADllOrAPackagesRootSpelledThroughALinkCycle_IsNoCandidate(bool dllIsCyclic, bool rootIsCyclic, bool candidate)
    {
        Layout();
        TrustRoots trust = TrustWith(rootIsCyclic ? CyclicPackagesRoot : RealPackagesRoot);
        string dll = DllIn(dllIsCyclic ? CyclicPackagesRoot : RealPackagesRoot);

        Assert.Equal(candidate, PackageSignatureTrust.TryGetCandidate(trust, dll, out _));
    }

    [Fact]
    public async Task EvaluatePackageAsync_APackagesRootInALinkCycle_IsRefusedWithAReasonAndNoNupkgAsync()
    {
        Layout();

        PackageSignatureTrust.PackageVerdict verdict = await PackageSignatureTrust.EvaluatePackageAsync(
            TrustWith(CyclicPackagesRoot), Path.Combine(_root, "dotnet", "dotnet"), _root, "some.package", "1.0.0", TestContext.Current.CancellationToken);

        Assert.Equal("the packages root cannot be resolved", verdict.Reason);
        Assert.Null(verdict.Nupkg);
    }

    // The dll is recorded as trusted under its cyclic spelling, in a cache whose packages root is cyclic too: only an
    // unresolvable path answering "not trusted" keeps it out; a fallback to the spelling would find the record.
    [Fact]
    public void Cache_ADllPathThroughALinkCycle_IsNotTrustedAndIsDescribedByTheFallback()
    {
        Layout();
        PackageSignatureTrust.Cache cache = new(TrustWith(CyclicPackagesRoot));
        string dll = DllIn(CyclicPackagesRoot);
        cache.Record(new PackageSignatureTrust.Candidate("some.package", "1.0.0", dll, Relative), reason: null);

        Assert.False(cache.IsTrustedAnalyzer(dll));
        Assert.Equal("not evaluated", cache.DescribeUntrusted(dll, "not evaluated"));
    }

    // `o1/o2/evil.dll` names `..\..\packages\...` : on Unix that is one file name inside o1/o2, not a climb to the real dll.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void TryGetCandidate_ALinkWhoseBackslashTargetNamesTheTrustedDll_IsNoCandidate()
    {
        Layout();
        string evil = Path.Combine(_root, "o1", "o2", "evil.dll");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(evil)!);
        _ = Directory.CreateSymbolicLink(evil, "..\\..\\packages\\some.package\\1.0.0\\analyzers\\dotnet\\cs\\X.dll");

        Assert.True(PackageSignatureTrust.TryGetCandidate(TrustWith(RealPackagesRoot), DllIn(RealPackagesRoot), out _), "control: the real dll is a candidate");
        Assert.False(PackageSignatureTrust.TryGetCandidate(TrustWith(RealPackagesRoot), evil, out _));
    }

    // The repository's name holds a literal backslash, which on Unix is part of the name. A packages root inside that repository is
    // excluded all the same; the control keeps the packages root outside it.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [UnsupportedOSPlatform("windows")]
    public void TryGetCandidate_ARepositoryWhoseNameHoldsABackslash_ExcludesAPackagesRootInsideIt(bool packagesInsideRepository, bool candidate)
    {
        Layout();
        string repository = Path.Combine(_root, "re\\po");
        _ = Directory.CreateDirectory(repository);
        string packagesRoot = packagesInsideRepository ? Path.Combine(repository, "packages") : RealPackagesRoot;
        if (packagesInsideRepository)
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(DllIn(packagesRoot))!);
            File.WriteAllText(DllIn(packagesRoot), "x");
        }

        TrustRoots trust = new(packagesRoot, Path.Combine(_root, "dotnet"), "10.0.0", repository);

        Assert.Equal(candidate, PackageSignatureTrust.TryGetCandidate(trust, DllIn(packagesRoot), out _));
    }

    [Fact]
    public void TryGetCandidate_ARepositoryRootInALinkCycle_IsNoCandidate()
    {
        Layout();
        TrustRoots trust = new(RealPackagesRoot, Path.Combine(_root, "dotnet"), "10.0.0", Path.Combine(CyclicPackagesRoot, "repo"));

        Assert.False(PackageSignatureTrust.TryGetCandidate(trust, DllIn(RealPackagesRoot), out _));
    }
}
