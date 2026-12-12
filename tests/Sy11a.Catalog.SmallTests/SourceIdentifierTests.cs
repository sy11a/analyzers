using Sy11a.Catalog.Analysis;
using Sy11a.Catalog.Model;

namespace Sy11a.Catalog.SmallTests;

public sealed class SourceIdentifierTests : IDisposable
{
    private const string NotThePinnedMeziantouVersion = "3.0.291";
    private const string NotThePinnedRoslynatorVersion = "5.0.0";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string NuGetPackage(string directoryName, string version, string? nuspecId)
    {
        string versionDirectory = _temp.Combine(".nuget", "packages", directoryName, version);
        _ = Directory.CreateDirectory(Path.Combine(versionDirectory, "analyzers", "dotnet", "cs"));
        if (nuspecId is not null)
        {
            File.WriteAllText(
                Path.Combine(versionDirectory, directoryName + ".nuspec"),
                $"<?xml version=\"1.0\"?><package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>{nuspecId}</id><version>{version}</version></metadata></package>");
        }
        return Path.Combine(versionDirectory, "analyzers", "dotnet", "cs", "X.dll");
    }

    [Fact]
    public void Sdk_analyzers_path_is_sdk_net_analyzers()
    {
        Source source = SourceIdentifier.Identify(
            "/usr/lib64/dotnet/sdk/10.0.106/Sdks/Microsoft.NET.Sdk/analyzers/cs/Microsoft.CodeAnalysis.CSharp.NetAnalyzers.dll",
            "10.0.106");

        Assert.Equal("SDK NetAnalyzers", source.Package);
        Assert.Equal("10.0.106", source.Version);
    }

    [Fact]
    public void Sdk_codestyle_path_is_sdk_code_style()
    {
        Source source = SourceIdentifier.Identify(
            "/usr/lib64/dotnet/sdk/10.0.106/Sdks/Microsoft.NET.Sdk/codestyle/cs/Microsoft.CodeAnalysis.CSharp.CodeStyle.dll",
            "10.0.106");

        Assert.Equal("SDK CodeStyle", source.Package);
        Assert.Equal("10.0.106", source.Version);
    }

    [Fact]
    public void NuGet_path_takes_id_with_canonical_casing_from_nuspec()
    {
        string dll = NuGetPackage("meziantou.analyzer", NotThePinnedMeziantouVersion, "Meziantou.Analyzer");

        Source source = SourceIdentifier.Identify(dll, "10.0.106");

        Assert.Equal("Meziantou.Analyzer", source.Package);
        Assert.Equal(NotThePinnedMeziantouVersion, source.Version);
    }

    [Fact]
    public void NuGet_path_without_nuspec_throws()
    {
        string dll = NuGetPackage("roslynator.analyzers", NotThePinnedRoslynatorVersion, nuspecId: null);

        _ = Assert.Throws<InvalidOperationException>(() => SourceIdentifier.Identify(dll, "10.0.106"));
    }

    [Fact]
    public void Test_gate_analyzer_path_is_the_sy11a_analyzers_package_with_the_given_version()
    {
        Source source = SourceIdentifier.Identify(
            "/repo/src/Sy11a.Analyzers.TestGate/bin/Debug/netstandard2.0/Sy11a.Analyzers.TestGate.dll",
            "10.0.106",
            new Source("Sy11a.Analyzers", "0.3.0"));

        Assert.Equal("Sy11a.Analyzers", source.Package);
        Assert.Equal("0.3.0", source.Version);
    }

    [Fact]
    public void Test_gate_analyzer_path_without_a_given_source_throws()
    {
        _ = Assert.Throws<InvalidOperationException>(() => SourceIdentifier.Identify(
            "/repo/src/Sy11a.Analyzers.TestGate/bin/Debug/netstandard2.0/Sy11a.Analyzers.TestGate.dll",
            "10.0.106"));
    }

    [Fact]
    public void Unrelated_path_throws()
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => SourceIdentifier.Identify("/opt/somewhere/else/Analyzer.dll", "10.0.106"));

        Assert.Contains("/opt/somewhere/else/Analyzer.dll", ex.Message, StringComparison.Ordinal);
    }
}
