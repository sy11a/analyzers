using Sy11a.Catalog.Analysis;

namespace Sy11a.Catalog.Tests;

// The real probe project, run in a private copy of the tree (#253). Roslyn resolves an
// analyzer's dependencies only from /analyzer paths, so the architecture analyzer needs
// Sy11a.Metrics and YamlDotNet listed beside it; otherwise the audit throws AD0001 unless a
// shared compiler server happens to have loaded them for another build (#356).
[Trait("Category", "EndToEnd")]
public sealed class ProbeProjectEndToEndTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task Probe_lists_the_architecture_analyzer_dependencies_from_its_folderAsync()
    {
        string copy = _temp.Combine("tree");
        RepositoryCopy.Create(AuditFixture.FindRepositoryRoot(), copy);
        string probe = Path.Combine(copy, "src", "Sy11a.Catalog", "Probe", "Probe.csproj");

        AnalyzerListProbeResult result = await AnalyzerListProbe.RunAsync(probe, copy, TestContext.Current.CancellationToken);

        List<string> paths = [.. result.AnalyzerPaths.Select(p => Path.GetFullPath(p))];
        string architecture = Assert.Single(paths, p => Path.GetFileName(p) is "Sy11a.Analyzers.Architecture.dll");
        string folder = Path.GetDirectoryName(architecture)!;
        foreach (string dependency in new[] { "Sy11a.Metrics.dll", "YamlDotNet.dll" })
        {
            Assert.True(
                paths.Contains(Path.Combine(folder, dependency), StringComparer.Ordinal),
                $"{dependency} is not listed from {folder}:{Environment.NewLine}{string.Join(Environment.NewLine, paths)}");
        }
    }
}
