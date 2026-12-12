using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The Microsoft targeting packs (microsoft.netcore.app.ref, microsoft.aspnetcore.app.ref) are no longer trusted by location when
/// a restore wrote them into the NuGet packages cache (decision 0009, #472): the cache is writable by the build, so a path
/// shape (even one pinned by the SDK's BundledVersions file) says nothing about the bytes. The packs the SDK itself ships under
/// the .NET root stay trusted, with the root.
/// </summary>
public sealed class TargetingPackTrustTests : IDisposable
{
    private const string NetCoreAnalyzer = "System.Text.Json.SourceGeneration.dll";
    private const string AspNetAnalyzer = "Microsoft.AspNetCore.App.Analyzers.dll";
    private const string AspNetBandAnalyzer = "Microsoft.Extensions.Logging.Generators.dll";

    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private string BundledVersionsPath() =>
        Path.Combine(_repo.NetCoreRoot, "sdk", AuditedSdk.Version, "Microsoft.NETCoreSdk.BundledVersions.props");

    // The file the former rule consulted; written so that a test proves it is no longer read.
    private void WriteRealisticBundledVersions()
    {
        string path = BundledVersionsPath();
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(
            path,
            """
            <Project>
              <ItemGroup>
                <KnownFrameworkReference Include="Microsoft.NETCore.App" TargetFramework="net8.0" TargetingPackName="Microsoft.NETCore.App.Ref" TargetingPackVersion="8.0.20" />
                <KnownFrameworkReference Include="Microsoft.AspNetCore.App" TargetFramework="net8.0" TargetingPackName="Microsoft.AspNetCore.App.Ref" TargetingPackVersion="8.0.20" />
              </ItemGroup>
            </Project>
            """);
    }

    private string Pack(string id, string version, params string[] tail) =>
        Path.Combine([_repo.PackagesRoot, id, version, .. tail]);

    private bool IsTrusted(string path)
    {
        CompiledProject project = _repo.AddProject("App", "net10.0");

        return PackageLocation.IsTrustedAnalyzerPath(_repo.Trust, path, project);
    }

    // Every shape the former rule trusted (a pinned version and a dll name the pack ships), and the shapes it refused anyway.
    public static TheoryData<string, string, string> CachePacks()
    {
        return new()
        {
            { "microsoft.netcore.app.ref", "8.0.20", "analyzers/dotnet/cs/" + NetCoreAnalyzer },
            { "microsoft.netcore.app.ref", "9.0.9", "analyzers/dotnet/cs/Microsoft.Interop.SourceGeneration.dll" },
            { "microsoft.aspnetcore.app.ref", "8.0.20", "analyzers/dotnet/cs/" + AspNetAnalyzer },
            { "microsoft.aspnetcore.app.ref", "8.0.20", "analyzers/dotnet/roslyn4.4/cs/" + AspNetBandAnalyzer },
            { "Microsoft.NETCore.App.Ref", "8.0.20", "analyzers/dotnet/cs/" + NetCoreAnalyzer },
            { "microsoft.netcore.app.ref", "10.0.0", "analyzers/dotnet/cs/" + NetCoreAnalyzer },
            { "microsoft.netcore.app.ref", "8.0.20", "analyzers/dotnet/cs/Evil.dll" },
            { "microsoft.aspnetcore.app.ref", "8.0.20", "analyzers/dotnet/cs/" + NetCoreAnalyzer },
            { "microsoft.netcore.app.ref", "8.0.21", "analyzers/dotnet/cs/" + NetCoreAnalyzer },
            { "microsoft.netcore.app.ref", "8.0.20", "analyzers/dotnet/cs/sub/" + NetCoreAnalyzer },
            { "microsoft.netcore.app.ref", "8.0.20", "ref/net8.0/" + NetCoreAnalyzer },
            { "microsoft.windowsdesktop.app.ref", "8.0.20", "analyzers/dotnet/cs/Anything.dll" },
        };
    }

    [Theory]
    [MemberData(nameof(CachePacks))]
    public void PackInTheNuGetCache_IsUntrusted(string id, string version, string tail) =>
        Assert.False(IsTrusted(Pack(id, version, tail.Split('/'))));

    // The SDK's BundledVersions file used to pin the (pack, version) pairs; it no longer decides anything.
    [Theory]
    [MemberData(nameof(CachePacks))]
    public void PackInTheNuGetCache_IsUntrustedEvenWhenTheSdkBundledVersionsFilePinsIt(string id, string version, string tail)
    {
        WriteRealisticBundledVersions();

        Assert.False(IsTrusted(Pack(id, version, tail.Split('/'))));
    }

    [Fact]
    public void RealFileInAPackFolderOfTheCache_IsUntrusted()
    {
        WriteRealisticBundledVersions();
        string real = Pack("microsoft.netcore.app.ref", "8.0.20", "analyzers", "dotnet", "cs", NetCoreAnalyzer);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(real)!);
        File.WriteAllText(real, "not an analyzer");

        Assert.False(IsTrusted(real));
    }

    [Fact]
    public void PackUnderTheNetCoreRootPacksFolder_IsTrustedWithoutABundledVersionsFile()
    {
        string path = Path.Combine(_repo.NetCoreRoot, "packs", "Microsoft.NETCore.App.Ref", "10.0.0", "analyzers", "dotnet", "cs", NetCoreAnalyzer);

        Assert.True(IsTrusted(path));
    }

    [Fact]
    public void AspNetCorePackUnderTheNetCoreRootPacksFolder_IsTrusted()
    {
        string path = Path.Combine(_repo.NetCoreRoot, "packs", "Microsoft.AspNetCore.App.Ref", "10.0.0", "analyzers", "dotnet", "roslyn4.4", "cs", AspNetBandAnalyzer);

        Assert.True(IsTrusted(path));
    }

    // The .NET root is trusted as a whole (it is read-only to the build and audited), so no pack shape is consulted there.
    [Fact]
    public void AnyDllNameUnderTheNetCoreRoot_IsTrusted()
    {
        string path = Path.Combine(_repo.NetCoreRoot, "packs", "Microsoft.NETCore.App.Ref", "10.0.0", "analyzers", "dotnet", "cs", "AnyName.dll");

        Assert.True(IsTrusted(path));
    }

    // The same pack name and version under the two roots: only the one under the .NET root is trusted.
    [Fact]
    public void SamePackInTheCacheAndUnderTheNetCoreRoot_IsTrustedOnlyUnderTheRoot()
    {
        WriteRealisticBundledVersions();
        string inCache = Pack("microsoft.netcore.app.ref", "8.0.20", "analyzers", "dotnet", "cs", NetCoreAnalyzer);
        string underRoot = Path.Combine(_repo.NetCoreRoot, "packs", "microsoft.netcore.app.ref", "8.0.20", "analyzers", "dotnet", "cs", NetCoreAnalyzer);

        Assert.False(IsTrusted(inCache));
        Assert.True(IsTrusted(underRoot));
    }

    // The consumer-visible effect: a project that loads a cached pack next to a suppressor's source loses the suppressor
    // exemption (it is not a build failure); the pack under the .NET root does not.
    [Fact]
    public void PackInTheCache_RefusesTheExemptionNamingIt()
    {
        WriteRealisticBundledVersions();
        string pack = Pack("microsoft.netcore.app.ref", "8.0.20", "analyzers", "dotnet", "cs", NetCoreAnalyzer);

        string? message = RefusalMessage([.. _repo.HealthyAnalyzers(), pack]);

        Assert.Equal(UntrustedAnalyzerRelative("microsoft.netcore.app.ref/8.0.20/analyzers/dotnet/cs/System.Text.Json.SourceGeneration.dll"), message);
    }

    [Fact]
    public void AspNetCorePackInTheCache_RefusesTheExemptionNamingIt()
    {
        string pack = Pack("microsoft.aspnetcore.app.ref", "8.0.20", "analyzers", "dotnet", "cs", AspNetAnalyzer);

        string? message = RefusalMessage([.. _repo.HealthyAnalyzers(), pack]);

        Assert.Equal(UntrustedAnalyzerRelative("microsoft.aspnetcore.app.ref/8.0.20/analyzers/dotnet/cs/Microsoft.AspNetCore.App.Analyzers.dll"), message);
    }

    [Fact]
    public void PackUnderTheNetCoreRoot_IsAcceptedAsALoadedAnalyzerNextToASuppressorsSource()
    {
        string pack = Path.Combine(_repo.NetCoreRoot, "packs", "Microsoft.NETCore.App.Ref", "10.0.0", "analyzers", "dotnet", "cs", NetCoreAnalyzer);

        string? message = RefusalMessage([.. _repo.HealthyAnalyzers(), pack]);

        Assert.Null(message);
    }

    // The refused analyzer is named relative to the packages root.
    private static string UntrustedAnalyzerRelative(string relative) =>
        $"CA1822 is suppressed by DiagnosticSuppressor MAS0001; exemption refused: the project loads an untrusted analyzer </{relative}>";

    private string? RefusalMessage(IReadOnlyList<string> analyzers)
    {
        _repo.Catalog = TestRepo.CatalogOf(("CA1822", "error"));
        string file = _repo.WriteSource("src/A.cs", "class A { }");
        _ = _repo.AddWith("Suppressed", "net10.0", p => p with { Analyzers = analyzers },
            new Diag("CA1822", "warning", file, 3, 5, Suppressions: [DiagSuppression.Suppressor("MAS0001")]));

        return _repo.Build().Findings.SingleOrDefault(f => f.RuleId is "SY-SUPPRESS")?.Message;
    }
}
