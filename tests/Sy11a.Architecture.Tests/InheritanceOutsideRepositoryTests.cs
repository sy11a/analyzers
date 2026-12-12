using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Metrics;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// The depth of inheritance stops at the first base from outside the repository: the base counts once, its own bases are
/// not walked. System bases still count nothing, and a missing delegate walks every base.
/// </summary>
public sealed class InheritanceOutsideRepositoryTests
{
    private const string Chain = "public class D { } public class C : D { } public class B : C { } public class A : B { }";

    private const string LibraryChain = "namespace Lib { public class B0 { } public class B1 : B0 { } public class B2 : B1 { } public class B3 : B2 { } public class B4 : B3 { } }";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static int? DepthOf(string source, string name, Func<INamedTypeSymbol, bool>? isOutsideRepository, bool useDelegate = true)
    {
        Compilation compilation = NetAnalyzersHarness.Compile(source);
        MetricsContext context = useDelegate
            ? new MetricsContext(compilation, Token, isOutsideRepository: isOutsideRepository)
            : new MetricsContext(compilation, Token);
        return NetAnalyzersHarness.Find(CodeMetricData.Compute(context), name).DepthOfInheritance;
    }

    private static MetadataReference Library(string filePath)
    {
        CSharpCompilation library = CSharpCompilation.Create(
            "Lib",
            [CSharpSyntaxTree.ParseText(LibraryChain, cancellationToken: Token)],
            [ManifestHarness.CoreLibraryReference, ManifestHarness.SystemRuntimeReference],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using MemoryStream image = new();
        Assert.True(library.Emit(image, cancellationToken: Token).Success, "the library does not compile");
        return MetadataReference.CreateFromImage(image.ToArray(), filePath: filePath);
    }

    // The SYA0104 findings of the metric run on source, compiled with library as a reference when one is given.
    private static async Task<Diagnostic[]> DepthFindingsAsync(string source, MetadataReference? library)
    {
        CSharpCompilation compilation = DependencyHarness.Compile(
            [(MetricHarness.SourcePath(0), source)],
            library is null ? null : [library],
            Token);
        DependencyHarness.AssertCompiles(compilation, Token);
        ImmutableArray<Diagnostic> found = await MetricHarness.AnalyzeAsync(compilation, MetricHarness.NoDebt, properties: null, Token);
        return [.. found.Where(d => string.Equals(d.Id, "SYA0104", StringComparison.Ordinal))];
    }

    [Fact]
    public void DepthOfInheritance_WhenNothingIsOutside_WalksTheWholeSourceChain()
        => Assert.Equal(expected: 3, DepthOf(Chain, "A", _ => false));

    [Fact]
    public void DepthOfInheritance_WhenABaseIsOutside_CountsItOnceAndDoesNotWalkItsBases()
        => Assert.Equal(expected: 2, DepthOf(Chain, "A", type => string.Equals(type.Name, "C", StringComparison.Ordinal)));

    [Fact]
    public void DepthOfInheritance_WhenTheDirectBaseIsOutside_IsOne()
        => Assert.Equal(expected: 1, DepthOf(Chain, "A", type => string.Equals(type.Name, "B", StringComparison.Ordinal)));

    [Fact]
    public void DepthOfInheritance_WithoutTheDelegate_WalksEveryNonSystemBase()
    {
        Assert.Equal(expected: 3, DepthOf(Chain, "A", isOutsideRepository: null, useDelegate: false));
        Assert.Equal(expected: 3, DepthOf(Chain, "A", isOutsideRepository: null));
    }

    [Fact]
    public void DepthOfInheritance_ForASystemBase_StaysZeroWhateverIsOutside()
    {
        const string Source = "public class E : System.ApplicationException { } public class F : System.InvalidOperationException { }";

        Assert.Equal(expected: 0, DepthOf(Source, "E", _ => true));
        Assert.Equal(expected: 0, DepthOf(Source, "F", _ => true));
        Assert.Equal(expected: 0, DepthOf(Source, "E", isOutsideRepository: null));
    }

    [Fact]
    public async Task DepthOfInheritance_ForABaseChainInAReferenceOutsideTheRepository_IsOneAndCleanAsync()
    {
        MetadataReference library = Library("/elsewhere/pkg/lib.dll");

        Diagnostic[] depth = await DepthFindingsAsync("public class Leaf : Lib.B4 { }", library);

        Assert.Empty(depth);
    }

    [Fact]
    public async Task DepthOfInheritance_ForABaseChainInAReferenceUnderTheRepository_IsWalkedAndFiresAsync()
    {
        MetadataReference library = Library("/repo/src/Lib/obj/Lib.dll");

        Diagnostic[] depth = await DepthFindingsAsync("public class Leaf : Lib.B4 { }", library);

        Diagnostic only = Assert.Single(depth);
        Assert.Contains("'Leaf' has a depth of inheritance of 5, over the limit of 3", only.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DepthOfInheritance_ForAChainDeclaredInSource_StillFiresAsync()
    {
        MetricSubject subject = MetricSubjects.Depth(4);

        Diagnostic[] depth = await DepthFindingsAsync(subject.Source, library: null);

        Diagnostic only = Assert.Single(depth);
        Assert.Contains($"'{subject.Display}' has a depth of inheritance of 4, over the limit of 3", only.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
