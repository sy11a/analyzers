using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sy11a.Analyzers.Architecture.Rules;
using static Sy11a.Architecture.Tests.ManifestHarness;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// <see cref="UseWalker.Walk"/> is what <c>sy11a-arch init</c> drafts from, the analyzer's syntax-node actions are what the
/// gate enforces: they must see the same names, the ones in XML-doc crefs included (issue #232).
/// </summary>
public sealed class UseWalkerTests
{
    private const string SourcePath = "/repo/Docs.cs";

    private const string Source = """
        namespace App.Other
        {
            public class Thing { public static void Run() { } public int Size; }
            public class Box<T> { }
        }

        namespace App.Docs
        {
            /// <summary>Code and docs: <see cref="App.Other.Thing"/>, <see cref="App.Other.Thing.Run"/>,
            /// <see cref="App.Other.Box{T}"/>, <see cref="Other.Thing"/> and <see cref="Other.Thing.Size"/>.</summary>
            /// <typeparam name="T">The kind; <typeparamref name="T"/>.</typeparam>
            public class Holder<T>
            {
                public App.Other.Thing Field;

                /// <summary>Keeps <paramref name="x"/> and <typeparamref name="T"/>; see <see cref="Other.Thing"/>.</summary>
                /// <param name="x">The <paramref name="x"/> value.</param>
                public void Method(int x) { App.Other.Thing.Run(); }
            }
        }
        """;

    private static readonly string _manifest = Lines(
        "version: 1",
        "layers:",
        "  Docs:",
        "    namespaces: [\"App.Docs\"]",
        "  Other:",
        "    namespaces: [\"App.Other\"]",
        "rules:",
        "  - from: Docs",
        "    to: [\"@dotnet-core\", Docs]",
        "    principle: docs",
        "  - from: Other",
        "    to: [\"@dotnet-core\"]",
        "    principle: other");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static IEnumerable<(string Path, string Text)> Sources(string text) => [(SourcePath, text)];

    private static (SyntaxTree Tree, SemanticModel Model) Bind(string text)
    {
        CSharpCompilation compilation = DependencyHarness.Compile(Sources(text), extraReferences: null, Token);
        SyntaxTree tree = compilation.SyntaxTrees.Single();
        return (tree, compilation.GetSemanticModel(tree));
    }

    private static SyntaxNode RootOf(SyntaxTree tree)
        => tree.TryGetRoot(out SyntaxNode? root) ? root : throw new InvalidOperationException("the tree is not parsed");

    private static bool InDocumentation(Use use)
        => RootOf(use.Location.SourceTree!).FindNode(use.Location.SourceSpan, findInsideTrivia: true).AncestorsAndSelf().OfType<DocumentationCommentTriviaSyntax>().Any();

    [Fact]
    public async Task Walk_UsesEqualTheNodesTheAnalyzerReportsAsync()
    {
        (SyntaxTree tree, SemanticModel model) = Bind(Source);
        Assert.Contains(RootOf(tree).DescendantNodes(descendIntoTrivia: true), n => n is CrefSyntax);

        (int Start, int Length)[] walked =
        [
            .. UseWalker.Walk(tree, model, Token)
                .Where(u => u.Used.TargetNamespace is "App.Other")
                .Select(u => (u.Location.SourceSpan.Start, u.Location.SourceSpan.Length))
                .Order(),
        ];

        Diagnostic[] reported =
        [
            .. (await DependencyHarness.RunAsync(_manifest, Sources(Source), Token))
                .Where(d => d.Id is "SYA0001"),
        ];
        (int Start, int Length)[] analyzed = [.. reported.Select(d => (d.Location.SourceSpan.Start, d.Location.SourceSpan.Length)).Order()];

        Assert.Equal(analyzed, walked);
        Assert.Contains(UseWalker.Walk(tree, model, Token), u => InDocumentation(u));
        Assert.Contains(UseWalker.Walk(tree, model, Token), u => !InDocumentation(u) && u.Used.TargetNamespace is "App.Other");
    }

    [Fact]
    public void Walk_ACrefToATypeAMemberAndAGenericTypeIsAUse()
    {
        const string source = """
            namespace App.Other { public class Thing { public static void Run() { } } public class Box<T> { } }
            namespace App.Docs
            {
                /// <see cref="App.Other.Thing"/>
                /// <see cref="App.Other.Thing.Run"/>
                /// <see cref="App.Other.Box{T}"/>
                public class Holder { }
            }
            """;
        (SyntaxTree tree, SemanticModel model) = Bind(source);

        string[] names = [.. UseWalker.Walk(tree, model, Token).Where(u => InDocumentation(u)).Select(u => u.Symbol.ToDisplayString()).Order(StringComparer.Ordinal)];

        Assert.Contains("App.Other.Thing", names, StringComparer.Ordinal);
        Assert.Contains("App.Other.Thing.Run()", names, StringComparer.Ordinal);
        Assert.Contains(names, n => n.StartsWith("App.Other.Box<", StringComparison.Ordinal));

        // Thing (own cref), Thing and Run (member cref: the container is a use of its own), Box<T>.
        Assert.Equal(4, names.Length);
    }

    [Fact]
    public void Walk_ParamrefAndTypeparamrefNamesYieldNoUse()
    {
        const string source = """
            namespace App.Docs
            {
                /// <typeparam name="T">The kind; <typeparamref name="T"/>.</typeparam>
                public class Holder<T>
                {
                    /// <param name="x">The <paramref name="x"/> value.</param>
                    public void Method(int x) { }
                }
            }
            """;
        (SyntaxTree tree, SemanticModel model) = Bind(source);

        IdentifierNameSyntax[] names = [.. RootOf(tree).DescendantNodes(descendIntoTrivia: true).OfType<XmlNameAttributeSyntax>().Select(a => a.Identifier)];

        Assert.Equal(["T", "T", "x", "x"], names.Select(n => n.Identifier.ValueText).Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.DoesNotContain(UseWalker.Walk(tree, model, Token), u => InDocumentation(u));
    }
}
