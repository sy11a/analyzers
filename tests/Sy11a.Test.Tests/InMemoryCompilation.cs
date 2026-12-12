using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Sy11a.Test.Tests;

// Builds a Roslyn compilation of in-memory sources against the runtime's core library.
internal static class InMemoryCompilation
{
    // #313: CreateFromFile copies CoreLib (14 MB) into native memory per call; Stryker reruns the tests per mutant, so one shared immutable reference is used.
    private static readonly Lazy<MetadataReference> _coreLib = new(
        static () => MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
        LazyThreadSafetyMode.ExecutionAndPublication);

    public static MetadataReference CoreLib => _coreLib.Value;

    public static CSharpCompilation Compile(params (string Path, string Text)[] files)
        => Compile(references: [], files);

    public static CSharpCompilation Compile(MetadataReference[] references, params (string Path, string Text)[] files)
    {
        SyntaxTree[] trees = [.. files.Select(static f => CSharpSyntaxTree.ParseText(f.Text, path: f.Path, cancellationToken: TestContext.Current.CancellationToken))];
        return CSharpCompilation.Create(
            "Tests",
            trees,
            [CoreLib, .. references],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }
}
