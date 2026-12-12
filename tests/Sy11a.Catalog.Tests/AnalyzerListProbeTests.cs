using Sy11a.Catalog.Analysis;

namespace Sy11a.Catalog.Tests;

// Stays in the large tier: the probe runs a real `dotnet msbuild`.
public sealed class AnalyzerListProbeTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    // A stand-in probe project: the real `dotnet msbuild` command runs against it, so the
    // JSON shape under test is the one msbuild really prints.
    private string WriteProbe(string analyzerItems)
    {
        return _temp.WriteFile(
            "probe.proj",
            $"""
            <Project>
              <Target Name="Restore" />
              <Target Name="ResolveReferences">
                <ItemGroup>{analyzerItems}</ItemGroup>
              </Target>
            </Project>
            """);
    }

    [Fact]
    public async Task Probe_without_an_Analyzer_item_throwsAsync()
    {
        string probe = WriteProbe(string.Empty);

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(async () => await AnalyzerListProbe.RunAsync(probe, _temp.Path, TestContext.Current.CancellationToken));

        Assert.Equal("Probe resolved no analyzer assemblies.", ex.Message);
    }

    [Fact]
    public async Task Probe_whose_analyzers_are_all_filtered_out_throwsAsync()
    {
        string probe = WriteProbe(
            """
            <Analyzer Include="/analyzers/Microsoft.CodeAnalysis.VisualBasic.NetAnalyzers.dll" />
            <Analyzer Include="/analyzers/Some.resources.dll" />
            """);

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(async () => await AnalyzerListProbe.RunAsync(probe, _temp.Path, TestContext.Current.CancellationToken));

        Assert.Equal("Probe resolved no analyzer assemblies.", ex.Message);
    }

    [Fact]
    public async Task Probe_with_a_real_analyzer_returns_its_pathAsync()
    {
        string probe = WriteProbe(
            """
            <Analyzer Include="/analyzers/Some.Analyzers.dll" />
            <Analyzer Include="/analyzers/Microsoft.CodeAnalysis.VisualBasic.NetAnalyzers.dll" />
            """);

        AnalyzerListProbeResult result = await AnalyzerListProbe.RunAsync(probe, _temp.Path, TestContext.Current.CancellationToken);

        Assert.Equal(["/analyzers/Some.Analyzers.dll"], result.AnalyzerPaths);
    }
}
