using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// <c>debt</c> and the analyzer draw the repository boundary of the depth of inheritance in the same place: a base chain
/// from a reference outside the repository counts once in both, so <c>debt</c> records no depth entry the analyzer would
/// call stale (SYA0106).
/// </summary>
public sealed class DebtDepthBoundaryTests
{
    private const string ManifestPath = "/work/architecture.yaml";

    private const string Repository = "/work";

    private const string Leaf = "T:App.Leaf";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The project App whose Leaf derives from a base chain of a reference outside the repository.
    internal static ProjectSpec[] OutsideChain()
    {
        MetadataReference bases = InMemorySolution.Library(
            "Bases",
            "namespace Bases { public class B1 { } public class B2 : B1 { } public class B3 : B2 { } public class B4 : B3 { } public class B5 : B4 { } }",
            Token);
        return [new ProjectSpec("App", IsTest: false, [new SourceFile("Leaf.cs", "namespace App { public class Leaf : Bases.B5 { } }")], References: [bases])];
    }

    private static ImmutableArray<MetricFinding> Measure(InMemorySolution solution, string? repositoryRoot)
    {
        (Dictionary<string, LoadedProject> projects, Dictionary<string, LoadedSolution> solutions) = DebtHarness.Maps(solution);
        List<ProjectInputs> inputs = DebtProjectMeasurer.MeasureAll(projects, solutions, new Dictionary<string, List<MetricDebtEntry>>(StringComparer.Ordinal), Token, repositoryRoot);
        return Assert.Single(inputs, input => string.Equals(input.Project, "App", StringComparison.Ordinal)).Findings;
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(InMemorySolution solution)
    {
        LoadedProject project = solution.Loaded.Projects[^1];
        AnalyzerOptions options = solution.Loaded.Solution.GetProject(project.ProjectId)!.AnalyzerOptions;
        AnalyzerOptions withManifest = new([new Manifest(ManifestPath, "version: 1\nrules: []\n")], options.AnalyzerConfigOptionsProvider);
        ImmutableArray<Diagnostic> found = await project.Compilation.WithAnalyzers([new MetricAnalyzer()], withManifest).GetAnalyzerDiagnosticsAsync(Token);

        // A thrown analyzer is an AD0001 among the diagnostics: "the analyzer finds none" would pass without an analysis.
        Assert.DoesNotContain(found, d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal));
        return found;
    }

    private static bool IsDepthOfLeaf(MetricFinding finding)
        => string.Equals(finding.Symbol?.GetDocumentationCommentId(), Leaf, StringComparison.Ordinal);

    [Fact]
    public async Task Debt_ForABaseChainFromOutsideTheRepository_RecordsNoDepthEntryAndTheAnalyzerFindsNoneAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(OutsideChain(), Token);

        ImmutableArray<MetricFinding> debt = Measure(solution, Repository);
        ImmutableArray<Diagnostic> analyzer = await AnalyzeAsync(solution);

        Assert.DoesNotContain(debt, finding => IsDepthOfLeaf(finding));
        Assert.DoesNotContain(analyzer, d => string.Equals(d.Id, "SYA0104", StringComparison.Ordinal) || string.Equals(d.Id, "SYA0106", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Debt_WithoutARepositoryRoot_WalksTheWholeChainAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(OutsideChain(), Token);

        ImmutableArray<MetricFinding> debt = Measure(solution, repositoryRoot: null);

        MetricFinding leaf = Assert.Single(debt, finding => IsDepthOfLeaf(finding));
        Assert.Equal(expected: 5, leaf.Value);
    }

    // The projects Bases with the base chain and App whose Leaf derives from it through a project reference.
    private static ProjectSpec[] RepositoryChain()
    {
        const string Chain = "namespace Bases { public class B1 { } public class B2 : B1 { } public class B3 : B2 { } public class B4 : B3 { } public class B5 : B4 { } }";
        return
        [
            new ProjectSpec("Bases", IsTest: false, [new SourceFile("Chain.cs", Chain)]),
            new ProjectSpec("App", IsTest: false, [new SourceFile("Leaf.cs", "namespace App { public class Leaf : Bases.B5 { } }")], ProjectReferences: ["Bases"]),
        ];
    }

    [Fact]
    public async Task Debt_ForABaseChainFromAProjectUnderTheRepository_RecordsTheDepthAndTheAnalyzerReportsItAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(RepositoryChain(), Token);

        await AssertLeafDepthRecordedAndReportedAsync(solution);
    }

    private static async Task AssertLeafDepthRecordedAndReportedAsync(InMemorySolution solution)
    {
        ImmutableArray<MetricFinding> debt = Measure(solution, Repository);
        ImmutableArray<Diagnostic> analyzer = await AnalyzeAsync(solution);

        MetricFinding leaf = Assert.Single(debt, finding => IsDepthOfLeaf(finding));
        Assert.Equal(expected: 5, leaf.Value);
        Assert.Contains(analyzer, d => string.Equals(d.Id, "SYA0104", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("'App.Leaf' has a depth of inheritance of 5", StringComparison.Ordinal));
    }

    private static CSharpCompilation ChainCompilation()
    {
        return CSharpCompilation.Create(
            "Bases",
            [CSharpSyntaxTree.ParseText("namespace Bases { public class B1 { } public class B2 : B1 { } public class B3 : B2 { } public class B4 : B3 { } public class B5 : B4 { } }", cancellationToken: Token)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    // The chain as a PE image whose file path lies under the repository root, like a vendored DLL.
    private static MetadataReference VendoredChain()
    {
        using MemoryStream image = new();
        Assert.True(ChainCompilation().Emit(image, cancellationToken: Token).Success, "the library does not compile");
        return MetadataReference.CreateFromImage(image.ToArray(), filePath: "/work/lib/Bases.dll");
    }

    [Fact]
    public async Task Debt_ForABaseChainFromAVendoredDllUnderTheRepository_RecordsTheDepthAndTheAnalyzerReportsItAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            [new ProjectSpec("App", IsTest: false, [new SourceFile("Leaf.cs", "namespace App { public class Leaf : Bases.B5 { } }")], References: [VendoredChain()])],
            Token);

        await AssertLeafDepthRecordedAndReportedAsync(solution);
    }

    private sealed class Manifest(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }
}
