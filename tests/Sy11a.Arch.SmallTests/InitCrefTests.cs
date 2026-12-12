using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// An edge that exists only in an XML-doc <c>cref</c> is an edge for the analyzer (issue #232), so the draft must allow it:
/// the draft is run through the real <see cref="DependencyAnalyzer"/>, not only through <see cref="InitSelfCheck"/>.
/// </summary>
public sealed class InitCrefTests
{
    private const string Other = "namespace App.Other { public class Thing { public static void Run() { } } public class Box<T> { } }\n";

    public static TheoryData<string> Crefs { get; } =
    [
        "App.Other.Thing",
        "App.Other.Thing.Run",
        "App.Other.Box{T}",
    ];

    [Theory]
    [MemberData(nameof(Crefs))]
    public async Task Draft_AnEdgeThatOnlyACrefHasIsAllowedAndTheAnalyzerAgreesAsync(string cref)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string source = Other + $"namespace App.Docs {{\n/// <summary>See <see cref=\"{cref}\"/>.</summary>\npublic class Holder {{ }}\n}}";
        using InMemorySolution solution = await InMemorySolution.CreateAsync(InMemorySolution.SingleApp(source), cancellationToken);
        Compilation compilation = solution.Loaded.Projects.Single().Compilation;
        SyntaxTree tree = compilation.SyntaxTrees.Single();
        Assert.True(tree.Options.DocumentationMode >= DocumentationMode.Parse);
        Assert.Contains((await tree.GetRootAsync(cancellationToken)).DescendantNodes(descendIntoTrivia: true), n => n is CrefSyntax);

        DraftOutcome.Ok ok = await Draft.OkAsync(solution, cancellationToken);
        IReadOnlyList<string> failures = await InitSelfCheck.CheckAsync(solution.Loaded, ok.Draft, ok.Uses, profileMode: false, cancellationToken);
        Diagnostic[] diagnostics = await RunAnalyzerAsync(compilation, InitYamlWriter.Write(ok.Draft), cancellationToken);

        Assert.Contains("App-Other", Draft.RuleOf(ok.Draft, "App-Docs").To, StringComparer.Ordinal);
        Assert.Empty(failures);
        Assert.DoesNotContain(diagnostics, d => d.Id.StartsWith("SYA", StringComparison.Ordinal));
    }

    private static async Task<Diagnostic[]> RunAnalyzerAsync(Compilation compilation, string manifest, CancellationToken cancellationToken)
    {
        ImmutableArray<AdditionalText> additional = [new ManifestText("/work/architecture.yaml", manifest)];
        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers(
            [new DependencyAnalyzer(), new ArchitectureManifestAnalyzer()],
            new AnalyzerOptions(additional, ProfileModeOptionsProvider.Wrap(inner: null, profileMode: false)));
        return [.. await withAnalyzers.GetAnalyzerDiagnosticsAsync(cancellationToken)];
    }

    private sealed class ManifestText(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override SourceText? GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }
}
