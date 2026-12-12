using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Gate.Verdicts;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// In-memory compilations and symbol lookups for the verdict tests.
/// </summary>
internal static class VerdictSource
{
    public static CSharpCompilation Compile(params string[] sources)
        => Compile(options: null, sources);

    public static CSharpCompilation Compile(CSharpParseOptions? options, params string[] sources)
    {
        List<SyntaxTree> trees = [];
        for (int i = 0; i < sources.Length; i++)
        {
            trees.Add(CSharpSyntaxTree.ParseText(sources[i], options, path: "/virtual/File" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".cs", cancellationToken: TestContext.Current.CancellationToken));
        }

        return Create(trees);
    }

    public static CSharpCompilation Create(IEnumerable<SyntaxTree> trees)
    {
        string runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        MetadataReference[] references =
        [
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDirectory, "System.Runtime.dll")),
        ];
        return CSharpCompilation.Create("VerdictTests", trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    /// <summary>
    /// The offset of the first occurrence of <paramref name="marker"/> in the tree's text.
    /// </summary>
    public static int PositionOf(SyntaxTree tree, string marker)
    {
        int index = tree.GetText(TestContext.Current.CancellationToken).ToString().IndexOf(marker, StringComparison.Ordinal);
        Assert.True(index >= 0, $"'{marker}' is not in the source.");
        return index;
    }

    public static ISymbol Declared(Compilation compilation, string documentationId)
        => Assert.Single(DocumentationCommentId.GetSymbolsForDeclarationId(documentationId, compilation));

    public static string HashOf(Compilation compilation, string documentationId)
        => SymbolIdentity.BodyHash(Declared(compilation, documentationId));

    public static VerdictEntry Entry(string rule, string symbol, string bodyHash, string reason = "because", string approved = "2026-10-17")
        => new(rule, symbol, bodyHash, reason, DateOnly.ParseExact(approved, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
}
