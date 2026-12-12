using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Arch.Cli;
using Sy11a.Metrics;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The repository boundary of sy11a-arch (#686, #789): the root is canonical, as git returns it. A reference is inside when
/// its spelled path is under the root, when its canonical path is, or when a spelled ancestor directory of it resolves to
/// the root, so a workspace reached through a link and an in-repository link that points outside both stay inside.
/// </summary>
public sealed class RepositoryBoundaryScopeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string LinkedRepository(TempDirectory temp, out string linkPath)
    {
        string real = Path.GetDirectoryName(temp.WriteFile("real/marker.txt", string.Empty))!;
        linkPath = temp.Combine("link");
        _ = Directory.CreateSymbolicLink(linkPath, real);
        return real;
    }

    private static void EmitLibrary(string path, MetadataReference corelib)
    {
        CSharpCompilation library = CSharpCompilation.Create(
            "Lib",
            [CSharpSyntaxTree.ParseText("public class Marker { }", cancellationToken: Token)],
            [corelib],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using FileStream output = File.Create(path);
        Assert.True(library.Emit(output, cancellationToken: Token).Success, "the library does not compile");
    }

    // The library is written to emitPath and referenced by referencePath, which may spell the same file through a link.
    private static CSharpCompilation CompilationReferencing(string emitPath, string referencePath)
    {
        MetadataReference corelib = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
        EmitLibrary(emitPath, corelib);
        return CSharpCompilation.Create("App", [], [corelib, MetadataReference.CreateFromFile(referencePath)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static bool IsMarkerOutside(CSharpCompilation compilation, string repositoryDirectory)
        => RepositoryBoundaryScope.Of(repositoryDirectory).IsOutside(compilation)(compilation.GetTypeByMetadataName("Marker")!);

    // The library as an image that claims referencePath as its file: the path is not read, so it may be dangling or cyclic.
    private static CSharpCompilation CompilationClaiming(TempDirectory temp, string referencePath)
    {
        MetadataReference corelib = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
        string emitted = temp.Combine("claimed.dll");
        EmitLibrary(emitted, corelib);
        MetadataReference claimed = MetadataReference.CreateFromImage(File.ReadAllBytes(emitted), filePath: referencePath);
        return CSharpCompilation.Create("App", [], [corelib, claimed], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    [Fact]
    public void BoundaryRoot_ForARepositoryReachedThroughALink_IsTheRealDirectoryForBothSpellings()
    {
        using TempDirectory temp = new();
        string real = LinkedRepository(temp, out string link);

        string fromReal = RepositoryBoundaryScope.Of(real).BoundaryRoot;
        string fromLink = RepositoryBoundaryScope.Of(link).BoundaryRoot;

        Assert.EndsWith("/real/", fromReal, StringComparison.Ordinal);
        Assert.Equal(fromReal, fromLink);
    }

    [Theory]
    [InlineData("real", "real")]
    [InlineData("real", "link")]
    [InlineData("link", "real")]
    [InlineData("link", "link")]
    public void IsOutside_ForAReferenceSpelledThroughTheLinkOrTheRealPath_IsInsideWhicheverSpellingTheRootHas(string rootSpelling, string referenceSpelling)
    {
        using TempDirectory temp = new();
        string real = LinkedRepository(temp, out string link);
        string Spell(string name) => string.Equals(name, "real", StringComparison.Ordinal) ? real : link;
        CSharpCompilation compilation = CompilationReferencing(Path.Combine(real, "lib.dll"), Path.Combine(Spell(referenceSpelling), "lib.dll"));

        Assert.False(IsMarkerOutside(compilation, Spell(rootSpelling)));
    }

    // temp/real/repo holds packages -> temp/shared; the returned compilations reference X.dll through the link (spelled under
    // linkParent, which is temp/real or temp/link -> temp/real) and Y.dll directly in the shared directory.
    private static (string Repository, CSharpCompilation ViaLink, CSharpCompilation Direct) RepositoryWithLinkOutside(TempDirectory temp, string linkParent)
    {
        string repository = Path.GetDirectoryName(temp.WriteFile("real/repo/marker.txt", string.Empty))!;
        string shared = Path.GetDirectoryName(temp.WriteFile("shared/marker.txt", string.Empty))!;
        _ = Directory.CreateSymbolicLink(Path.Combine(repository, "packages"), shared);
        _ = Directory.CreateSymbolicLink(temp.Combine("link"), temp.Combine("real"));
        CSharpCompilation viaLink = CompilationReferencing(Path.Combine(shared, "X.dll"), temp.Combine(linkParent, "repo", "packages", "X.dll"));
        CSharpCompilation direct = CompilationReferencing(Path.Combine(shared, "Y.dll"), Path.Combine(shared, "Y.dll"));
        return (repository, viaLink, direct);
    }

    [Theory]
    [InlineData("real", false)]
    [InlineData("link", true)]
    public void IsOutside_ForAnInRepositoryLinkThatPointsOutside_IsInsideWhicheverSpellingTheRepositoryIsReachedByAndAnOutsideSpellingStaysOutside(string linkParent, bool plainSaysOutside)
    {
        using TempDirectory temp = new();
        (string repository, CSharpCompilation viaLink, CSharpCompilation direct) = RepositoryWithLinkOutside(temp, linkParent);

        Assert.False(IsMarkerOutside(viaLink, repository));
        Assert.Equal(plainSaysOutside, RepositoryBoundary.IsOutside(viaLink, RepositoryBoundary.RootFromDirectory(repository))(viaLink.GetTypeByMetadataName("Marker")!));
        Assert.True(IsMarkerOutside(direct, repository));
    }

    [Fact]
    public void IsOutside_ForOneCompilation_GivesOneDelegateSoTheAnswersAreKeptAcrossSymbols()
    {
        using TempDirectory temp = new();
        string real = LinkedRepository(temp, out _);
        CSharpCompilation compilation = CompilationReferencing(Path.Combine(real, "lib.dll"), Path.Combine(real, "lib.dll"));
        CSharpCompilation other = CompilationReferencing(Path.Combine(real, "lib2.dll"), Path.Combine(real, "lib2.dll"));
        RepositoryBoundaryScope scope = RepositoryBoundaryScope.Of(real);

        Assert.Same(scope.IsOutside(compilation), scope.IsOutside(compilation));
        Assert.NotSame(scope.IsOutside(compilation), scope.IsOutside(other));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void For_ForNoRepository_IsNull(string? repositoryRoot) => Assert.Null(RepositoryBoundaryScope.For(repositoryRoot));

    [Fact]
    public void For_ForARepository_IsTheScopeOfThatRepository()
    {
        using TempDirectory temp = new();
        string real = LinkedRepository(temp, out _);

        Assert.Equal(RepositoryBoundaryScope.Of(real).BoundaryRoot, RepositoryBoundaryScope.For(real)!.BoundaryRoot);
    }

    [Theory]
    [InlineData("cycle")]
    [InlineData("dangling")]
    public void IsOutside_ForAReferenceWhoseAncestorCannotBeResolved_IsOutsideAndDoesNotThrow(string kind)
    {
        using TempDirectory temp = new();
        string repository = Path.GetDirectoryName(temp.WriteFile("repo/marker.txt", string.Empty))!;
        if (string.Equals(kind, "cycle", StringComparison.Ordinal))
        {
            _ = Directory.CreateSymbolicLink(temp.Combine("a"), temp.Combine("b"));
            _ = Directory.CreateSymbolicLink(temp.Combine("b"), temp.Combine("a"));
        }
        else
        {
            _ = Directory.CreateSymbolicLink(temp.Combine("a"), temp.Combine("missing"));
        }

        CSharpCompilation compilation = CompilationClaiming(temp, temp.Combine("a", "x", "lib.dll"));

        Assert.True(IsMarkerOutside(compilation, repository));
    }

    [Fact]
    public void Of_ForALinkRetargetedBetweenRuns_SeesTheNewTargetInTheNewScopeOnly()
    {
        using TempDirectory temp = new();
        _ = temp.WriteFile("first/marker.txt", string.Empty);
        _ = temp.WriteFile("second/marker.txt", string.Empty);
        string link = temp.Combine("link");
        _ = Directory.CreateSymbolicLink(link, temp.Combine("first"));
        RepositoryBoundaryScope before = RepositoryBoundaryScope.Of(link);
        Directory.Delete(link);
        _ = Directory.CreateSymbolicLink(link, temp.Combine("second"));
        RepositoryBoundaryScope after = RepositoryBoundaryScope.Of(link);

        Assert.EndsWith("/first/", before.BoundaryRoot, StringComparison.Ordinal);
        Assert.EndsWith("/second/", after.BoundaryRoot, StringComparison.Ordinal);
    }

    [Fact]
    public void IsOutside_ForAReferenceSpelledThroughALinkToTheRepository_IsInsideWhereThePlainComparisonSaysOutside()
    {
        using TempDirectory temp = new();
        string real = LinkedRepository(temp, out string link);
        CSharpCompilation compilation = CompilationReferencing(Path.Combine(real, "lib.dll"), Path.Combine(link, "lib.dll"));
        INamedTypeSymbol marker = compilation.GetTypeByMetadataName("Marker")!;

        Func<INamedTypeSymbol, bool> scoped = RepositoryBoundaryScope.Of(real).IsOutside(compilation);
        Func<INamedTypeSymbol, bool> plain = RepositoryBoundary.IsOutside(compilation, RepositoryBoundary.RootFromDirectory(real));

        Assert.False(scoped(marker));
        Assert.True(plain(marker));
    }

    // parent/a and parent/b link to each other: any path through either is a link cycle.
    private static void LinkCycle(string parent)
    {
        _ = Directory.CreateSymbolicLink(Path.Combine(parent, "a"), Path.Combine(parent, "b"));
        _ = Directory.CreateSymbolicLink(Path.Combine(parent, "b"), Path.Combine(parent, "a"));
    }

    // The cycle is inside the repository. A reference spelled under the root stays inside, as for the analyzer; the same
    // cycle reached through a link outside the root cannot be resolved and is outside.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void IsOutside_ForAReferenceThroughALinkCycleInsideTheRoot_IsOutsideOnlyWhenSpelledOutsideIt(bool spelledUnderTheRoot, bool outside)
    {
        using TempDirectory temp = new();
        string repository = Path.GetDirectoryName(temp.WriteFile("repo/marker.txt", string.Empty))!;
        LinkCycle(repository);
        _ = Directory.CreateSymbolicLink(temp.Combine("outer"), Path.Combine(repository, "a"));
        string spelled = spelledUnderTheRoot ? Path.Combine(repository, "a") : temp.Combine("outer");
        CSharpCompilation compilation = CompilationClaiming(temp, Path.Combine(spelled, "x", "lib.dll"));

        Assert.Equal(outside, IsMarkerOutside(compilation, repository));
    }

    // real is the repository and ws links to it; real/lib and other/lib are links to themselves. The reference's own path cannot be
    // resolved, but its spelled ancestor ws resolves to the root, so it is inside; the same cycle under a directory that does not
    // resolve to the root is outside.
    [Theory]
    [InlineData("ws", false)]
    [InlineData("other", true)]
    public void IsOutside_ForAReferenceInALinkCycleBelowASpelledAncestor_IsInsideOnlyWhenThatAncestorResolvesToTheRoot(string ancestor, bool outside)
    {
        using TempDirectory temp = new();
        string repository = Path.GetDirectoryName(temp.WriteFile("real/marker.txt", string.Empty))!;
        string other = Path.GetDirectoryName(temp.WriteFile("other/marker.txt", string.Empty))!;
        _ = Directory.CreateSymbolicLink(temp.Combine("ws"), repository);
        _ = Directory.CreateSymbolicLink(Path.Combine(repository, "lib"), Path.Combine(repository, "lib"));
        _ = Directory.CreateSymbolicLink(Path.Combine(other, "lib"), Path.Combine(other, "lib"));
        CSharpCompilation compilation = CompilationClaiming(temp, temp.Combine(ancestor, "lib", "x.dll"));

        Assert.Equal(outside, IsMarkerOutside(compilation, repository));
    }

    [Theory]
    [InlineData("Of")]
    [InlineData("For")]
    public void ScopeOfARootInsideALinkCycle_ThrowsUnresolvableRootException(string factory)
    {
        using TempDirectory temp = new();
        LinkCycle(temp.Path);
        string root = temp.Combine("a", "repo");

        UnresolvableRootException exception = Assert.Throws<UnresolvableRootException>(
            () => string.Equals(factory, "Of", StringComparison.Ordinal) ? RepositoryBoundaryScope.Of(root) : RepositoryBoundaryScope.For(root));

        Assert.Contains(root, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportUnexpected_ForAnUnresolvableRootException_ExitsTwoAndNamesTheRoot()
    {
        using StringWriter error = new();

        int exitCode = Sy11a.Arch.Program.ReportUnexpected(UnresolvableRootException.For("/some/root"), error);

        Assert.Equal(2, exitCode);
        Assert.Contains("/some/root", error.ToString(), StringComparison.Ordinal);
    }
}
