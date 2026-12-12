using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Arch.Cli;
using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The YAML of <c>init</c> (0004 Shape 4 step 7): hand written, deterministic, quoted, sorted.
/// </summary>
public sealed class InitYamlWriterTests
{
    private const string Header =
        "# Drafted by sy11a-arch init: every observed edge is allowed. Structure it into modules, layers and rules\n"
        + "# (case 0003 R-071) before it is merged.\n";

    [Fact]
    public void Write_ProducesTheExactTextForASmallDraft()
    {
        InitDraft draft = new(
            [new LayerSpec("App-Shared", "App.Shared"), new LayerSpec("App-Domain", "App.Domain"), new LayerSpec("global", string.Empty)],
            [new RuleSpec("global", ["App-Domain"]), new RuleSpec("App-Domain", ["@dotnet-core", "App-Shared", "N:Newtonsoft.Json"])],
            [
                Draft.Debt("App", "M:App.Domain.Order.Validate", cyclomatic: 31),
                Draft.Debt("App", "T:App.Domain.Order", maintainability: 7, coupling: 120, depth: 6),
            ]);

        const string Expected = Header
            + "version: 1\n"
            + "layers:\n"
            + "  App-Domain:\n"
            + "    namespaces: [\"App.Domain\"]\n"
            + "  App-Shared:\n"
            + "    namespaces: [\"App.Shared\"]\n"
            + "  global:\n"
            + "    namespaces: [\"<global>\"]\n"
            + "rules:\n"
            + "  - from: \"App-Domain\"\n"
            + "    to: [\"@dotnet-core\", \"App-Shared\", \"N:Newtonsoft.Json\"]\n"
            + "    principle: \"observed\"\n"
            + "  - from: \"global\"\n"
            + "    to: [\"App-Domain\"]\n"
            + "    principle: \"observed\"\n"
            + "metric_debt:\n"
            + "  - project: \"App\"\n"
            + "    symbol: \"M:App.Domain.Order.Validate\"\n"
            + "    cyclomatic_complexity: 31\n"
            + "  - project: \"App\"\n"
            + "    symbol: \"T:App.Domain.Order\"\n"
            + "    maintainability_index: 7\n"
            + "    class_coupling: 120\n"
            + "    depth_of_inheritance: 6\n";

        Assert.Equal(Expected, InitYamlWriter.Write(draft));
    }

    [Fact]
    public void Write_AnEmptyDraftKeepsVersionAndEmptyRulesOnly()
    {
        InitDraft draft = new([], [], []);

        Assert.Equal(Header + "version: 1\nrules: []\n", InitYamlWriter.Write(draft));
    }

    [Fact]
    public void Write_EscapesBackslashesAndQuotesInScalars()
    {
        InitDraft draft = new(
            [new LayerSpec("L", "A.B")],
            [new RuleSpec("L", ["N:Odd\\Name\"Quoted"])],
            [Draft.Debt("P\"1", "M:A.B.C(System.String\\)", cyclomatic: 26)]);

        string text = InitYamlWriter.Write(draft);

        Assert.Contains("    to: [\"N:Odd\\\\Name\\\"Quoted\"]\n", text, StringComparison.Ordinal);
        Assert.Contains("  - project: \"P\\\"1\"\n", text, StringComparison.Ordinal);
        Assert.Contains("    symbol: \"M:A.B.C(System.String\\\\)\"\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_OmitsTheSectionsThatAreEmptyExceptVersionAndRules()
    {
        InitDraft layersOnly = new([new LayerSpec("L", "A")], [], []);
        InitDraft debtOnly = new([], [], [Draft.Debt("P", "M:A.B", cyclomatic: 26)]);

        string withLayers = InitYamlWriter.Write(layersOnly);
        string withDebt = InitYamlWriter.Write(debtOnly);

        Assert.DoesNotContain("metric_debt", withLayers, StringComparison.Ordinal);
        Assert.Contains("layers:\n", withLayers, StringComparison.Ordinal);
        Assert.Contains("rules: []\n", withLayers, StringComparison.Ordinal);
        Assert.DoesNotContain("layers:", withDebt, StringComparison.Ordinal);
        Assert.Contains("rules: []\nmetric_debt:\n", withDebt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Write_TwoDraftsOfTheSameSolutionAreByteEqualAsync()
    {
        const string Source = "namespace App.Shared { public class Money { } }\nnamespace App.Domain { public class D { public App.Shared.Money M; public static int Go(int x) { return x; } } }";

        string first = InitYamlWriter.Write((await Draft.OkAsync(Source, TestContext.Current.CancellationToken)).Draft);
        string second = InitYamlWriter.Write((await Draft.OkAsync(Source, TestContext.Current.CancellationToken)).Draft);

        Assert.Equal(first, second);
        Assert.Equal(
            Header
            + "version: 1\nlayers:\n  App-Domain:\n    namespaces: [\"App.Domain\"]\n  App-Shared:\n    namespaces: [\"App.Shared\"]\n"
            + "rules:\n  - from: \"App-Domain\"\n    to: [\"@dotnet-core\", \"App-Shared\"]\n    principle: \"observed\"\n",
            first);
    }

    [Fact]
    public async Task Write_TheTextOfADraftParsesWithoutProblemsAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            [
                new ProjectSpec(
                    "App",
                    IsTest: false,
                    [
                        new SourceFile("Shared.cs", "namespace App.Shared { public class Money { } }\npublic class G { }"),
                        new SourceFile("Domain.cs", "using System.Linq;\nnamespace App.Domain { public class D { public App.Shared.Money M; public G Global; public int Count(int[] a) => a.Count(); " + Draft.Method("Big", 30) + " } }"),
                    ]),
            ],
            TestContext.Current.CancellationToken);
        DraftOutcome.Ok ok = await Draft.OkAsync(solution, TestContext.Current.CancellationToken);

        ManifestParseResult parsed = ManifestParser.Parse("<draft>", SourceText.From(InitYamlWriter.Write(ok.Draft)));

        Assert.True(parsed.Success, string.Join("; ", parsed.Problems.Select(p => p.Message)));
        Assert.Empty(parsed.Problems);
        Assert.Equal(["App-Domain", "App-Shared", "global"], parsed.Manifest!.Layers.Select(l => l.Name).Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal("App", Assert.Single(parsed.Manifest.MetricDebt).Project);
    }
}
