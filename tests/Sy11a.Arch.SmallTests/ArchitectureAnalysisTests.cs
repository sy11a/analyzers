using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// <see cref="ArchitectureAnalysis.Get"/> over the additional files of one compilation: exactly one file named
/// architecture.yaml is the manifest; none, two, and one that does not parse are SYA0901 problems.
/// </summary>
public sealed class ArchitectureAnalysisTests
{
    private const string ValidManifest = "version: 1\nrules: []\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A fresh compilation each time: the result is cached per compilation.
    private static ArchitectureAnalysisResult Analyze(params AdditionalText[] files)
        => ArchitectureAnalysis.Get(CSharpCompilation.Create("App"), [.. files], Token);

    private static string Message(Diagnostic diagnostic) => diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("/repo/architecture.yaml")]
    [InlineData(@"C:\repo\architecture.yaml")]
    [InlineData("architecture.yaml")]
    public void OneManifestThatParses_IsValidWithNoDiagnostic(string path)
    {
        ArchitectureAnalysisResult result = Analyze(new ExtraFile("/repo/other.yaml", "x: ["), new ExtraFile(path, ValidManifest));

        Assert.True(result.ManifestIsValid);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void NoAdditionalFile_IsTheNoManifestProblemWithoutALocation()
    {
        ArchitectureAnalysisResult result = Analyze();

        Assert.False(result.ManifestIsValid);
        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("SYA0901", diagnostic.Id);
        Assert.Equal(Location.None, diagnostic.Location);
        Assert.StartsWith("no architecture.yaml found above the project", Message(diagnostic), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/repo/architecture.yml")]
    [InlineData("/repo/Architecture.yaml")]
    [InlineData("/repo/architecture.yaml/notes.txt")]
    [InlineData("/repo/my-architecture.yaml")]
    public void AFileThatIsNotNamedArchitectureYaml_IsNotTheManifest(string path)
    {
        ArchitectureAnalysisResult result = Analyze(new ExtraFile(path, ValidManifest));

        Assert.False(result.ManifestIsValid);
        Assert.StartsWith("no architecture.yaml found", Message(Assert.Single(result.Diagnostics)), StringComparison.Ordinal);
    }

    [Fact]
    public void TwoManifests_AreOneProblemNamingBothPathsInTheirOrder()
    {
        ArchitectureAnalysisResult result = Analyze(new ExtraFile("/repo/b/architecture.yaml", ValidManifest), new ExtraFile("/repo/a/architecture.yaml", ValidManifest));

        Assert.False(result.ManifestIsValid);
        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(Location.None, diagnostic.Location);
        Assert.StartsWith(
            "more than one architecture.yaml was passed to the compiler: '/repo/b/architecture.yaml', '/repo/a/architecture.yaml'",
            Message(diagnostic),
            StringComparison.Ordinal);
    }

    [Fact]
    public void AManifestThatDoesNotParse_IsAProblemLocatedInTheManifest()
    {
        ArchitectureAnalysisResult result = Analyze(new ExtraFile("/repo/architecture.yaml", "version: 1\nrules: [\n"));

        Assert.False(result.ManifestIsValid);
        Assert.NotEmpty(result.Diagnostics);
        Assert.All(result.Diagnostics, d =>
        {
            Assert.Equal("SYA0901", d.Id);
            Assert.Equal("/repo/architecture.yaml", d.Location.GetLineSpan().Path);
        });
    }

    [Fact]
    public void AManifestWithoutText_IsReadAsAnEmptyFile()
    {
        ArchitectureAnalysisResult withoutText = Analyze(new ExtraFile("/repo/architecture.yaml", text: null));
        ArchitectureAnalysisResult empty = Analyze(new ExtraFile("/repo/architecture.yaml", string.Empty));

        Assert.Equal(empty.ManifestIsValid, withoutText.ManifestIsValid);
        Assert.Equal(empty.Diagnostics.Select(d => Message(d)), withoutText.Diagnostics.Select(d => Message(d)), StringComparer.Ordinal);
    }

    [Fact]
    public void TheResult_IsCachedPerCompilation()
    {
        Compilation compilation = CSharpCompilation.Create("App");

        ArchitectureAnalysisResult first = ArchitectureAnalysis.Get(compilation, [new ExtraFile("/repo/architecture.yaml", ValidManifest)], Token);
        ArchitectureAnalysisResult second = ArchitectureAnalysis.Get(compilation, [], Token);

        Assert.Same(first, second);
        Assert.True(second.ManifestIsValid);
    }

    private sealed class ExtraFile(string path, string? text) : AdditionalText
    {
        public override string Path => path;

        public override SourceText? GetText(CancellationToken cancellationToken = default) => text is null ? null : SourceText.From(text);
    }
}
