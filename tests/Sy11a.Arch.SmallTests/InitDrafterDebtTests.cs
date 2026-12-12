using Microsoft.CodeAnalysis;
using Sy11a.Analyzers.Architecture;
using Sy11a.Arch.Cli;
using Sy11a.Metrics;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The metric debt of the draft (0004 Shape 4 step 6): one entry per (project, symbol) over a threshold, values from
/// <c>CodeMetricData</c>, sorted by (project, symbol); test projects give debt too.
/// </summary>
public sealed class InitDrafterDebtTests
{
    private const int OverTheThreshold = 30;

    private static string Wrap(string ns, string type, params string[] methods)
        => $"namespace {ns} {{ public static class {type} {{\n{string.Concat(methods)}}} }}";

    private static CodeMetricData? Find(CodeMetricData node, string documentationId)
    {
        if (node.Symbol.GetDocumentationCommentId() == documentationId)
        {
            return node;
        }

        return node.Children.Select(child => Find(child, documentationId)).FirstOrDefault(found => found is not null);
    }

    [Fact]
    public async Task Debt_AMethodOverTheThresholdGivesOneEntryWithItsComplexityAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            InMemorySolution.SingleApp(Wrap("App.Domain", "Rules", Draft.Method("Validate", OverTheThreshold), Draft.Method("Small", 3))),
            TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await Draft.OkAsync(solution, TestContext.Current.CancellationToken);

        CodeMetricData root = CodeMetricData.Compute(new MetricsContext(solution.Loaded.Projects[0].Compilation, TestContext.Current.CancellationToken));
        CodeMetricData measured = Find(root, "M:App.Domain.Rules.Validate(System.Int32)")!;
        MetricDebtDraftEntry entry = Assert.Single(ok.Draft.MetricDebt);
        Assert.Equal("App", entry.Project);
        Assert.Equal("M:App.Domain.Rules.Validate(System.Int32)", entry.Symbol);
        Assert.Equal(measured.CyclomaticComplexity, entry.CyclomaticComplexity);
        Assert.Equal(OverTheThreshold + 1, entry.CyclomaticComplexity);
        Assert.Null(entry.MaintainabilityIndex);
        Assert.Null(entry.ClassCoupling);
        Assert.Null(entry.DepthOfInheritance);
    }

    [Fact]
    public async Task Debt_AMethodAtTheThresholdGivesNoEntryAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            InMemorySolution.SingleApp(Wrap("App", "Rules", Draft.Method("AtTheLimit", 14))),
            TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await Draft.OkAsync(solution, TestContext.Current.CancellationToken);

        Assert.Empty(ok.Draft.MetricDebt);
    }

    [Fact]
    public async Task Debt_OneEntryPerSymbolCarriesAllItsFailingMetricsAsync()
    {
        const int Huge = 400;
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            InMemorySolution.SingleApp(Wrap("App", "Rules", Draft.Method("Huge", Huge))),
            TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await Draft.OkAsync(solution, TestContext.Current.CancellationToken);

        CodeMetricData root = CodeMetricData.Compute(new MetricsContext(solution.Loaded.Projects[0].Compilation, TestContext.Current.CancellationToken));
        CodeMetricData measured = Find(root, "M:App.Rules.Huge(System.Int32)")!;
        MetricDebtDraftEntry entry = Assert.Single(ok.Draft.MetricDebt, e => e.Symbol is "M:App.Rules.Huge(System.Int32)");
        Assert.Equal(measured.CyclomaticComplexity, entry.CyclomaticComplexity);
        Assert.Equal(Huge + 1, entry.CyclomaticComplexity);
        Assert.Equal(measured.MaintainabilityIndex, entry.MaintainabilityIndex);
        Assert.True(entry.MaintainabilityIndex < 20, "the maintainability index of such a method is under the threshold");
        Assert.Equal(ok.Draft.MetricDebt.Count, ok.Draft.MetricDebt.Select(e => (e.Project, e.Symbol)).Distinct().Count());
    }

    [Fact]
    public async Task Debt_IsSortedByProjectThenSymbolAndIncludesTestProjectsAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            [
                new ProjectSpec("Zeta", IsTest: false, [new SourceFile("Z.cs", Wrap("Zeta", "Z", Draft.Method("Beta", OverTheThreshold), Draft.Method("Alpha", OverTheThreshold)))]),
                new ProjectSpec("Alpha.Tests", IsTest: true, [new SourceFile("T.cs", Wrap("Alpha.Tests", "T", Draft.Method("Slow", OverTheThreshold)))]),
                new ProjectSpec("Alpha", IsTest: false, [new SourceFile("A.cs", Wrap("Alpha", "A", Draft.Method("Only", OverTheThreshold)))]),
            ],
            TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await Draft.OkAsync(solution, TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                ("Alpha", "M:Alpha.A.Only(System.Int32)"),
                ("Alpha.Tests", "M:Alpha.Tests.T.Slow(System.Int32)"),
                ("Zeta", "M:Zeta.Z.Alpha(System.Int32)"),
                ("Zeta", "M:Zeta.Z.Beta(System.Int32)"),
            ],
            ok.Draft.MetricDebt.Select(e => (e.Project, e.Symbol)));
        Assert.All(ok.Draft.MetricDebt, e => Assert.Equal(OverTheThreshold + 1, e.CyclomaticComplexity));
    }

    [Theory]
    [InlineData("Rules.g.cs", "")]
    [InlineData("Rules.cs", "// <auto-generated/>\n")]
    public async Task Debt_AMethodOverTheThresholdInGeneratedCodeGivesNoEntryAsync(string fileName, string header)
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            [new ProjectSpec("App", IsTest: false, [new SourceFile(fileName, header + Wrap("App", "Rules", Draft.Method("Validate", OverTheThreshold)))])],
            TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await Draft.OkAsync(solution, TestContext.Current.CancellationToken);

        Assert.Empty(ok.Draft.MetricDebt);
    }

    [Fact]
    public async Task Debt_AMethodOverTheThresholdInAFileTheEditorConfigMarksGeneratedGivesNoEntryAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            [
                new ProjectSpec(
                    "App",
                    IsTest: false,
                    [new SourceFile("Rules.cs", Wrap("App", "Rules", Draft.Method("Validate", OverTheThreshold)))],
                    EditorConfig: "root = true\n[*.cs]\ngenerated_code = true\n"),
            ],
            TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await Draft.OkAsync(solution, TestContext.Current.CancellationToken);

        Assert.Empty(ok.Draft.MetricDebt);
    }

    [Fact]
    public async Task Debt_APartialTypeOverTheThresholdWithOneHandWrittenPartGivesAnEntryAsync()
    {
        MetadataReference bases = InMemorySolution.Library(
            "Bases",
            "namespace Bases { public class B1 { } public class B2 : B1 { } public class B3 : B2 { } public class B4 : B3 { } public class B5 : B4 { } public class B6 : B5 { } }",
            TestContext.Current.CancellationToken);
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            [
                new ProjectSpec(
                    "App",
                    IsTest: false,
                    [
                        new SourceFile("Deep.g.cs", "namespace App { public partial class Deep : Bases.B6 { } }"),
                        new SourceFile("Deep.cs", "namespace App { public partial class Deep { } }"),
                    ],
                    References: [bases]),
            ],
            TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await Draft.OkAsync(solution, TestContext.Current.CancellationToken);

        INamedTypeSymbol deep = solution.Loaded.Projects[0].Compilation.GetTypeByMetadataName("App.Deep")!;
        Assert.EndsWith("Deep.g.cs", deep.Locations[0].SourceTree!.FilePath, StringComparison.Ordinal);
        MetricDebtDraftEntry entry = Assert.Single(ok.Draft.MetricDebt);
        Assert.Equal("T:App.Deep", entry.Symbol);
        Assert.True(entry.DepthOfInheritance > MetricEvaluator.ThresholdFor("depth_of_inheritance", deep), "the depth of inheritance is over the threshold");
    }
}
