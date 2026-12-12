using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Metrics;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// The boundary of the repository: a source type, a project reference and an assembly under the root are inside; any other
/// assembly is outside, and the root matches whole directory names only.
/// </summary>
public sealed class RepositoryBoundaryTests
{
    private const string LibrarySource = "namespace Lib { public class B0 { } public class B1 : B0 { } public class B2 : B1 { } public class B3 : B2 { } public class B4 : B3 { } public class G<T> : B3 { } }";

    private const string ConsumerSource = "public class Leaf { }";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static CSharpCompilation LibraryCompilation()
    {
        return CSharpCompilation.Create(
            "Lib",
            [CSharpSyntaxTree.ParseText(LibrarySource, cancellationToken: Token)],
            [ManifestHarness.CoreLibraryReference, ManifestHarness.SystemRuntimeReference],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static MetadataReference ImageReference(string filePath)
    {
        using MemoryStream image = new();
        Assert.True(LibraryCompilation().Emit(image, cancellationToken: Token).Success, "the library does not compile");
        return MetadataReference.CreateFromImage(image.ToArray(), filePath: filePath);
    }

    private static CSharpCompilation Consumer(string source, MetadataReference reference)
        => DependencyHarness.Compile([(MetricHarness.SourcePath(0), source)], [reference], Token);

    private static bool IsOutside(CSharpCompilation consumer, string root, string typeName)
    {
        INamedTypeSymbol type = consumer.GetTypeByMetadataName(typeName)!;
        return RepositoryBoundary.IsOutside(consumer, root)(type);
    }

    private static async Task<Diagnostic[]> DepthFindingsAsync(CSharpCompilation compilation)
    {
        DependencyHarness.AssertCompiles(compilation, Token);
        ImmutableArray<Diagnostic> found = await MetricHarness.AnalyzeAsync(compilation, MetricHarness.NoDebt, properties: null, Token);
        return [.. found.Where(d => string.Equals(d.Id, "SYA0104", StringComparison.Ordinal))];
    }

    [Fact]
    public void IsOutside_ForATypeFromAProjectReference_IsInside()
    {
        CSharpCompilation consumer = Consumer(ConsumerSource, LibraryCompilation().ToMetadataReference());

        Assert.False(IsOutside(consumer, "/repo/", "Lib.B0"));
        Assert.False(IsOutside(consumer, string.Empty, "Lib.B0"));
    }

    private const string ReferenceOption = "build_property.Sy11aProjectReferenceAssemblies";

    private static bool IsOutsideWith(CSharpCompilation consumer, string root, Func<string, string>? canonicalize, string? referenceProperty)
    {
        INamedTypeSymbol type = consumer.GetTypeByMetadataName("Lib.B0")!;
        return RepositoryBoundary.IsOutside(consumer, root, canonicalize, RepositoryBoundary.ParseProjectReferencePaths(referenceProperty))(type);
    }

    private static string LinkToReal(string path) => path.Replace("/link/", "/real/", StringComparison.Ordinal);

    private static async Task<Diagnostic[]> DepthFindingsWithPropertyAsync(CSharpCompilation compilation, string? referenceProperty)
    {
        DependencyHarness.AssertCompiles(compilation, Token);
        Dictionary<string, string> properties = referenceProperty is null ? [with(global::System.StringComparer.Ordinal)] : new(StringComparer.Ordinal) { [ReferenceOption] = referenceProperty };
        ImmutableArray<Diagnostic> found = await MetricHarness.AnalyzeAsync(compilation, MetricHarness.NoDebt, properties, Token);
        return [.. found.Where(d => string.Equals(d.Id, "SYA0104", StringComparison.Ordinal))];
    }

    [Fact]
    public void IsOutside_ForAReferenceUnderTheRoot_IsInside()
    {
        CSharpCompilation consumer = Consumer(ConsumerSource, ImageReference("/repo/src/Lib/obj/Lib.dll"));

        Assert.False(IsOutside(consumer, "/repo/", "Lib.B0"));
    }

    [Fact]
    public void IsOutside_ForAReferenceInASiblingDirectoryWithTheSamePrefix_IsOutside()
    {
        CSharpCompilation consumer = Consumer(ConsumerSource, ImageReference("/repo2/lib.dll"));

        Assert.True(IsOutside(consumer, "/repo/", "Lib.B0"));
    }

    [Fact]
    public void IsOutside_ForAReferenceWithoutAFilePath_IsOutside()
    {
        CSharpCompilation consumer = Consumer(ConsumerSource, ImageReference(string.Empty));

        Assert.True(IsOutside(consumer, "/repo/", "Lib.B0"));
    }

    [Fact]
    public void IsOutside_ForATypeDeclaredInSource_IsInside()
    {
        CSharpCompilation consumer = Consumer(ConsumerSource, ImageReference("/elsewhere/lib.dll"));

        Assert.False(IsOutside(consumer, "/repo/", "Leaf"));
    }

    [Fact]
    public void RootFromManifestPath_ForAnEmptyPath_IsEmpty()
        => Assert.Equal(string.Empty, RepositoryBoundary.RootFromManifestPath(string.Empty));

    [Fact]
    public void RootFromManifestPath_ForAManifest_IsItsDirectoryWithATrailingSlash()
    {
        Assert.Equal("/repo/", RepositoryBoundary.RootFromManifestPath("/repo/architecture.yaml"));
        Assert.Equal("/repo/", RepositoryBoundary.RootFromDirectory("/repo"));
    }

    [Fact]
    public async Task DepthOfInheritance_ForAChainReachedThroughAProjectReference_StillFiresAsync()
    {
        CSharpCompilation consumer = Consumer("public class Leaf : Lib.B4 { }", LibraryCompilation().ToMetadataReference());

        Diagnostic only = Assert.Single(await DepthFindingsAsync(consumer));
        Assert.Contains("'Leaf' has a depth of inheritance of 5, over the limit of 3", only.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DepthOfInheritance_ForAConstructedGenericBaseOutsideTheRepository_IsOneAndCleanAsync()
    {
        CSharpCompilation consumer = Consumer("public class Leaf : Lib.G<int> { }", ImageReference("/elsewhere/pkg/lib.dll"));

        Assert.Empty(await DepthFindingsAsync(consumer));
    }

    [Fact]
    public async Task DepthOfInheritance_ForAConstructedGenericBaseUnderTheRepository_IsWalkedAndFiresAsync()
    {
        CSharpCompilation consumer = Consumer("public class Leaf : Lib.G<int> { }", ImageReference("/repo/src/Lib/obj/Lib.dll"));

        Diagnostic only = Assert.Single(await DepthFindingsAsync(consumer));
        Assert.Contains("'Leaf' has a depth of inheritance of 5, over the limit of 3", only.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("|")]
    [InlineData("| |")]
    public void ParseProjectReferencePaths_ForAValueWithoutAPath_IsNull(string? value)
        => Assert.Null(RepositoryBoundary.ParseProjectReferencePaths(value));

    [Fact]
    public void ParseProjectReferencePaths_ForAWrappedValue_GivesTheEntriesWithoutTheEmptyOnes()
        => Assert.Equal<string>(["/a", "/b"], RepositoryBoundary.ParseProjectReferencePaths("|/a|/b|"), StringComparer.Ordinal);

    [Fact]
    public void ParseProjectReferencePaths_ForAWrappedValueWithSpaceAtTheEnds_KeepsTheSpace()
    {
        IReadOnlyCollection<string>? paths = RepositoryBoundary.ParseProjectReferencePaths("|/a/ x%20|/b/%20y|");

        Assert.Equal<string>(["/a/ x ", "/b/ y"], paths, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("%E2%80%A8", "\u2028")]
    [InlineData("%C2%85", "\u0085")]
    [InlineData("%E2%80%A9", "\u2029")]
    public void ParseProjectReferencePaths_DecodesTheUnicodeLineBreaks(string encoded, string expected)
    {
        IReadOnlyCollection<string>? paths = RepositoryBoundary.ParseProjectReferencePaths($"|/x/a{encoded}b/L.dll|");

        Assert.Equal<string>([$"/x/a{expected}b/L.dll"], paths, StringComparer.Ordinal);
    }

    [Fact]
    public void ParseProjectReferencePaths_SplitsOnTheBarDropsEmptyEntriesAndNormalizes()
    {
        IReadOnlyCollection<string>? paths = RepositoryBoundary.ParseProjectReferencePaths("/a/X.dll||/b/./c/../Y.dll| |/c//Z.dll/");

        Assert.Equal<string>(["/a/X.dll", "/b/Y.dll", "/c/Z.dll"], paths, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("/elsewhere/out/ref/Lib.dll")]
    [InlineData("/elsewhere/out/ref/Lib.dll/")]
    [InlineData("/elsewhere/out/x/../ref/Lib.dll")]
    [InlineData("/elsewhere/./out//ref/Lib.dll")]
    [InlineData("/other/Lib.dll|/elsewhere/out/ref/Lib.dll")]
    public void IsOutside_ForAReferenceOutsideTheRootThatIsAProjectReference_IsInside(string referenceProperty)
    {
        CSharpCompilation consumer = Consumer(ConsumerSource, ImageReference("/elsewhere/out/ref/Lib.dll"));

        Assert.False(IsOutsideWith(consumer, "/repo/", canonicalize: null, referenceProperty));
    }

    [Theory]
    [InlineData("/elsewhere/out/ref/Lib.dll", "/elsewhere/out/x/../ref/Lib.dll")]
    [InlineData("/elsewhere/out/ref/Lib.dll/", "/elsewhere/out/ref/Lib.dll")]
    public void IsOutside_ForAReferenceSpelledDifferentlyFromTheSetEntry_IsInside(string setEntry, string referencePath)
    {
        CSharpCompilation consumer = Consumer(ConsumerSource, ImageReference(referencePath));

        Assert.False(IsOutsideWith(consumer, "/repo/", canonicalize: null, setEntry));
    }

    [Theory]
    [InlineData("/other/pkg/Lib.dll")]
    [InlineData("/elsewhere/out/Lib.dll")]
    [InlineData("/elsewhere/out/ref/Lib.dll.bak")]
    [InlineData("/elsewhere/out/ref")]
    public void IsOutside_ForALookalikeWithTheSameFileNameAtAnotherPath_IsOutside(string lookalikePath)
    {
        CSharpCompilation consumer = Consumer(ConsumerSource, ImageReference(lookalikePath));

        Assert.True(IsOutsideWith(consumer, "/repo/", canonicalize: null, "/elsewhere/out/ref/Lib.dll"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("|")]
    public void IsOutside_WithoutAProjectReferenceSet_KeepsTheBoundaryByTheRootAlone(string? referenceProperty)
    {
        CSharpCompilation outside = Consumer(ConsumerSource, ImageReference("/elsewhere/out/ref/Lib.dll"));
        CSharpCompilation inside = Consumer(ConsumerSource, ImageReference("/repo/obj/Lib.dll"));

        Assert.True(IsOutsideWith(outside, "/repo/", canonicalize: null, referenceProperty));
        Assert.False(IsOutsideWith(inside, "/repo/", canonicalize: null, referenceProperty));
    }

    [Fact]
    public void IsOutside_WithACanonicalizer_ComparesTheRealPathOfTheReference()
    {
        CSharpCompilation consumer = Consumer(ConsumerSource, ImageReference("/link/repo/src/Lib.dll"));

        Assert.True(IsOutsideWith(consumer, "/real/repo/", canonicalize: null, referenceProperty: null));
        Assert.False(IsOutsideWith(consumer, "/real/repo/", path => LinkToReal(path), referenceProperty: null));
    }

    [Fact]
    public void IsOutside_WithACanonicalizer_StillSeesAReferenceThatLeavesTheRootThroughALink()
    {
        CSharpCompilation consumer = Consumer(ConsumerSource, ImageReference("/link/other/Lib.dll"));

        Assert.True(IsOutsideWith(consumer, "/real/repo/", path => LinkToReal(path), referenceProperty: null));
    }

    [Fact]
    public void RootFromDirectory_WithACanonicalizer_IsTheRealDirectoryWithATrailingSlash()
    {
        Assert.Equal("/real/repo/", RepositoryBoundary.RootFromDirectory("/link/repo", path => LinkToReal(path)));
        Assert.Equal("/repo/", RepositoryBoundary.RootFromDirectory("/repo", _ => string.Empty));
    }

    [Fact]
    public async Task DepthOfInheritance_ForAChainFromAProjectReferenceBuiltOutsideTheRepository_FiresAsync()
    {
        CSharpCompilation consumer = Consumer("public class Leaf : Lib.B4 { }", ImageReference("/elsewhere/out/ref/Lib.dll"));

        Diagnostic only = Assert.Single(await DepthFindingsWithPropertyAsync(consumer, "/elsewhere/out/ref/Lib.dll"));
        Assert.Contains("'Leaf' has a depth of inheritance of 5, over the limit of 3", only.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("/other/pkg/Lib.dll")]
    public async Task DepthOfInheritance_ForAChainFromAnExternalAssemblyOutsideTheRepository_IsOneAndCleanAsync(string? referenceProperty)
    {
        CSharpCompilation consumer = Consumer("public class Leaf : Lib.B4 { }", ImageReference("/elsewhere/out/ref/Lib.dll"));

        Assert.Empty(await DepthFindingsWithPropertyAsync(consumer, referenceProperty));
    }

    [Fact]
    public void ParseProjectReferencePaths_DecodesEachEncodedEntryBeforeNormalizing()
    {
        IReadOnlyCollection<string>? paths = RepositoryBoundary.ParseProjectReferencePaths("/x/a%7Cb/L.dll|/x/a%23b/./L.dll|%2Fx%2Fa%3Bb%2FL.dll|/x/a%0Ab/L.dll");

        Assert.Equal<string>(["/x/a|b/L.dll", "/x/a#b/L.dll", "/x/a;b/L.dll", "/x/a\nb/L.dll"], paths, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("/x/a#b/L.dll")]
    [InlineData("/x/a;b/L.dll")]
    [InlineData("/x/a|b/L.dll")]
    [InlineData("/x/a\r\nb/L.dll")]
    [InlineData("/x/a%23b/L.dll")]
    public void ParseProjectReferencePaths_GivesBackAPathThatWasEscapedWithEscapeDataString(string path)
    {
        string encoded = Uri.EscapeDataString(path);

        IReadOnlyCollection<string>? paths = RepositoryBoundary.ParseProjectReferencePaths(encoded + "|" + encoded);

        Assert.Equal<string>([path, path], paths, StringComparer.Ordinal);
    }

    [Fact]
    public void RootFromDirectory_ForTheRootOfTheFileSystem_IsTheSlash()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A rooted path without a drive is a Unix spelling.");

        Assert.Equal("/", RepositoryBoundary.RootFromDirectory("/"));
    }

    [Fact]
    public void RootFromDirectory_ForADriveRoot_KeepsItsSeparator()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "A drive root exists on Windows only.");

        Assert.Equal("C:/", RepositoryBoundary.RootFromDirectory("C:\\"));
    }

    // A reference at referencePath that canonicalizes to canonicalPath, against a canonical root.
    [Theory]
    [InlineData("/repo/packages/X.dll", "/shared/X.dll", "/repo/", false)]
    [InlineData("/alias/lib.dll", "/real/repo/lib.dll", "/real/repo/", false)]
    [InlineData("/alias/lib.dll", "/repo/lib.dll", "/repo/", false)]
    [InlineData("/alias/lib.dll", "/repo/lib.dll", "/real/repo/", true)]
    [InlineData("/elsewhere/lib.dll", "/shared/lib.dll", "/repo/", true)]
    public void IsOutside_WithACanonicalizer_InsideWhenTheSpellingOrTheCanonicalPathIsUnderTheRoot(
        string referencePath,
        string canonicalPath,
        string root,
        bool expectedOutside)
    {
        CSharpCompilation consumer = Consumer(ConsumerSource, ImageReference(referencePath));
        INamedTypeSymbol type = consumer.GetTypeByMetadataName("Lib.B0")!;

        bool outside = RepositoryBoundary.IsOutside(consumer, root, path => string.Equals(path, referencePath, StringComparison.Ordinal) ? canonicalPath : path)(type);

        Assert.Equal(expectedOutside, outside);
    }

    // The canonicalizer is a map: a path that is not a key resolves to itself.
    private static bool IsOutsideByMap(string referencePath, string root, Dictionary<string, string> map)
    {
        CSharpCompilation consumer = Consumer(ConsumerSource, ImageReference(referencePath));
        INamedTypeSymbol type = consumer.GetTypeByMetadataName("Lib.B0")!;

        return RepositoryBoundary.IsOutside(consumer, root, path => map.GetValueOrDefault(path, path))(type);
    }

    [Fact]
    public void IsOutside_WithAMapCanonicalizer_InsideWhenASpelledAncestorResolvesToTheRoot()
    {
        Dictionary<string, string> map = new(StringComparer.Ordinal) { ["/alias/packages/X.dll"] = "/shared/X.dll", ["/alias"] = "/repo" };

        Assert.False(IsOutsideByMap("/alias/packages/X.dll", "/repo/", map));
    }

    [Fact]
    public void IsOutside_WithAMapCanonicalizer_OutsideWhenNoSpelledAncestorUpToTheFileSystemRootResolvesToTheRoot()
    {
        Dictionary<string, string> map = new(StringComparer.Ordinal) { ["/elsewhere/deep/X.dll"] = "/shared/X.dll" };

        Assert.True(IsOutsideByMap("/elsewhere/deep/X.dll", "/repo/", map));
    }

    [Fact]
    public void IsOutside_ForSeveralTypesOfOneReference_ResolvesTheReferencePathOnce()
    {
        CSharpCompilation consumer = Consumer(ConsumerSource, ImageReference("/elsewhere/Lib.dll"));
        int calls = 0;
        Func<INamedTypeSymbol, bool> isOutside = RepositoryBoundary.IsOutside(consumer, "/repo/", path =>
        {
            calls++;
            return path;
        });

        string[] names = ["Lib.B0", "Lib.B1", "Lib.B2", "Lib.B3", "Lib.B0"];
        foreach (string name in names)
        {
            Assert.True(isOutside(consumer.GetTypeByMetadataName(name)!));
        }

        int afterFirstPass = calls;
        Assert.True(isOutside(consumer.GetTypeByMetadataName("Lib.B4")!));
        Assert.Equal(afterFirstPass, calls);
    }
}
