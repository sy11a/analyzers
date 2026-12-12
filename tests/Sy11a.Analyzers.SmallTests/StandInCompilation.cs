using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Xunit;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// The in-memory compilations behind the suppressor cases: the stand-in analyzer, the publicly signed stand-in reference
/// assemblies, and an analyzed compilation that allows unsafe code.
/// </summary>
internal static class StandInCompilation
{
    /// <summary>
    /// Compiles the analyzer <paramref name="typeName"/> from <paramref name="source"/> into memory and loads it: an
    /// analyzer declared in a test project would make it an analyzer project (RS1036, RS1041). The factory passes its
    /// two arguments to the analyzer's constructor.
    /// </summary>
    public static Func<string, bool, DiagnosticAnalyzer> LoadAnalyzer(string source, string typeName)
    {
        Type analyzer = LoadAnalyzerType(source, typeName);
        return (id, flag) => (DiagnosticAnalyzer)Activator.CreateInstance(analyzer, id, flag)!;
    }

    /// <summary>
    /// The analyzer type <paramref name="typeName"/>, compiled from <paramref name="source"/> into memory and loaded.
    /// </summary>
    public static Type LoadAnalyzerType(string source, string typeName)
    {
        using MemoryStream image = new();
        EmitResult result = TestGateAnalyzerHarness.CompileWithoutErrors(source, TestGateAnalyzerHarness.PlatformReferences)
            .Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success);
        return Assembly.Load(image.ToArray()).GetType(typeName, throwOnError: true)!;
    }

    /// <summary>
    /// A reference assembly named <paramref name="assemblyName"/>, publicly signed with the hex
    /// <paramref name="publicKey"/>; an empty key leaves it unsigned, without a public-key token.
    /// </summary>
    public static MetadataReference EmitReference(string assemblyName, string source, IEnumerable<MetadataReference> references, string publicKey)
    {
        CSharpCompilation compilation = TestGateAnalyzerHarness.CompileWithoutErrors(source, references).WithAssemblyName(assemblyName);
        if (publicKey.Length > 0)
        {
            compilation = compilation.WithOptions(
                compilation.Options.WithCryptoPublicKey([.. Convert.FromHexString(publicKey)]).WithPublicSign(true));
        }

        using MemoryStream image = new();
        EmitResult result = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, assemblyName);
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    /// <summary>
    /// A library compilation of <paramref name="source"/> with unsafe code allowed, which the test asserts has no
    /// compiler error.
    /// </summary>
    public static Compilation CompileUnsafe(string source, IEnumerable<MetadataReference> references)
    {
        CSharpCompilation compilation = CSharpCompilation.Create(
            "Tests",
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity is DiagnosticSeverity.Error));
        return compilation;
    }
}
