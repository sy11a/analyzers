using Sy11a.Gate.Verdicts;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// <see cref="VerdictCompilations"/> built from Csc invocations over real files: the symbol at a position, and the
/// fail-closed verdict check across target frameworks and projects.
/// </summary>
public sealed class VerdictCompilationsTests : IDisposable
{
    private const string MethodId = "M:App.C.M~System.Int32";

    // Line 5 is the method, column 18 its name; line 7 is a comment, lines 8, 10 and 12 are directives.
    private const string TriviaSource = """
        namespace App;

        internal sealed class C
        {
            internal int M()
            {
                // a comment
        #if DEBUG
                return 1;
        #else
                return 2;
        #endif
            }
        }
        """;

    private const string ConditionalMethodSource = """
        namespace App;

        internal sealed class C
        {
        #if NET8_0
            internal int M() => 1;
        #endif
        }
        """;

    private readonly CscWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task KeyAt_AtATokenOfTheMember_GivesTheMemberWithAFullLengthHashAsync()
    {
        _workspace.Write("App/C.cs", TriviaSource);
        VerdictCompilations compilations = await _workspace.BuildAsync(_workspace.Invocation("App", "net10.0", ["App/C.cs"]));

        SymbolKey? name = compilations.KeyAt("App/C.cs", 5, 18, ["App"]);
        SymbolKey? activeBranch = compilations.KeyAt("App/C.cs", 11, 9, ["App"]);

        Assert.NotNull(name);
        Assert.Equal(MethodId, name.Symbol);
        Assert.Matches("^sha256:[0-9a-f]{64}$", name.BodyHash);
        Assert.Equal(name, activeBranch);
    }

    [Theory]
    [InlineData(7, 9)]
    [InlineData(7, 1)]
    [InlineData(7, 20)]
    [InlineData(11, 1)]
    [InlineData(8, 1)]
    [InlineData(8, 5)]
    [InlineData(10, 1)]
    [InlineData(12, 3)]
    public async Task KeyAt_InACommentLeadingWhitespaceOrADirectiveInsideTheMethod_IsNullAsync(int line, int column)
    {
        _workspace.Write("App/C.cs", TriviaSource);
        VerdictCompilations compilations = await _workspace.BuildAsync(_workspace.Invocation("App", "net10.0", ["App/C.cs"]));

        Assert.Null(compilations.KeyAt("App/C.cs", line, column, ["App"]));
        Assert.NotNull(compilations.KeyAt("App/C.cs", 5, 18, ["App"]));
    }

    [Fact]
    public async Task CheckAll_WhenTheBodyDiffersBetweenTwoTargetFrameworksOfOneProject_IsChangedWhicheverHashIsUsedAsync()
    {
        _workspace.Write("net8/C.cs", Method(1));
        _workspace.Write("net10/C.cs", Method(2));
        VerdictCompilations compilations = await _workspace.BuildAsync(
            _workspace.Invocation("App", "net8.0", ["net8/C.cs"]),
            _workspace.Invocation("App", "net10.0", ["net10/C.cs"]));
        SymbolKey net8 = compilations.KeyAt("net8/C.cs", 5, 18, ["App"])!;
        SymbolKey net10 = compilations.KeyAt("net10/C.cs", 5, 18, ["App"])!;

        VerdictCheckResult withNet8 = Assert.Single(compilations.CheckAll([VerdictSource.Entry("CA1822", MethodId, net8.BodyHash)], static _ => true));
        VerdictCheckResult withNet10 = Assert.Single(compilations.CheckAll([VerdictSource.Entry("CA1822", MethodId, net10.BodyHash)], static _ => true));

        Assert.NotEqual(net8.BodyHash, net10.BodyHash, StringComparer.Ordinal);
        Assert.Equal(VerdictState.Changed, withNet8.State);
        Assert.Equal(VerdictState.Changed, withNet10.State);
    }

    [Fact]
    public async Task CheckAll_WhenTwoTargetFrameworksOfOneProjectHaveTheSameBody_IsValidAsync()
    {
        _workspace.Write("net8/C.cs", Method(1));
        _workspace.Write("net10/C.cs", Method(1));
        VerdictCompilations compilations = await _workspace.BuildAsync(
            _workspace.Invocation("App", "net8.0", ["net8/C.cs"]),
            _workspace.Invocation("App", "net10.0", ["net10/C.cs"]));
        SymbolKey key = compilations.KeyAt("net8/C.cs", 5, 18, ["App"])!;

        VerdictCheckResult result = Assert.Single(compilations.CheckAll([VerdictSource.Entry("CA1822", MethodId, key.BodyHash)], static _ => true));

        Assert.Equal(VerdictState.Valid, result.State);
    }

    [Fact]
    public async Task CheckAll_WhenTheSymbolIsDeclaredInOnlyOneTargetFrameworkOfAProject_IsChangedAsync()
    {
        _workspace.Write("App/C.cs", ConditionalMethodSource);
        VerdictCompilations compilations = await _workspace.BuildAsync(
            _workspace.Invocation("App", "net8.0", ["App/C.cs"], ["NET8_0"]),
            _workspace.Invocation("App", "net10.0", ["App/C.cs"]));
        SymbolKey key = compilations.KeyAt("App/C.cs", 6, 18, ["App"])!;

        VerdictCheckResult result = Assert.Single(compilations.CheckAll([VerdictSource.Entry("CA1822", key.Symbol, key.BodyHash)], static _ => true));

        Assert.Equal("M:App.C.M~System.Int32", key.Symbol);
        Assert.Equal(VerdictState.Changed, result.State);
    }

    [Fact]
    public async Task CheckAll_WhenTheSymbolIsDeclaredInEveryTargetFrameworkOfAProject_IsValidAsync()
    {
        _workspace.Write("App/C.cs", ConditionalMethodSource);
        VerdictCompilations compilations = await _workspace.BuildAsync(
            _workspace.Invocation("App", "net8.0", ["App/C.cs"], ["NET8_0"]),
            _workspace.Invocation("App", "net10.0", ["App/C.cs"], ["NET8_0"]));
        SymbolKey key = compilations.KeyAt("App/C.cs", 6, 18, ["App"])!;

        VerdictCheckResult result = Assert.Single(compilations.CheckAll([VerdictSource.Entry("CA1822", key.Symbol, key.BodyHash)], static _ => true));

        Assert.Equal(VerdictState.Valid, result.State);
    }

    [Fact]
    public async Task CheckAll_WhenTheSameFileIsInTwoProjectsAndBothMatch_IsValidAsync()
    {
        _workspace.Write("Shared/C.cs", Method(1));
        VerdictCompilations compilations = await _workspace.BuildAsync(
            _workspace.Invocation("A", "net10.0", ["Shared/C.cs"]),
            _workspace.Invocation("B", "net10.0", ["Shared/C.cs"]));
        SymbolKey key = compilations.KeyAt("Shared/C.cs", 5, 18, ["B"])!;

        VerdictCheckResult result = Assert.Single(compilations.CheckAll([VerdictSource.Entry("CA1822", key.Symbol, key.BodyHash)], static _ => true));

        Assert.Equal(VerdictState.Valid, result.State);
    }

    [Fact]
    public async Task CheckAll_WhenTwoProjectsDeclareTheSymbolAndOnlyOneMatches_IsChangedAsync()
    {
        _workspace.Write("A/C.cs", Method(1));
        _workspace.Write("B/C.cs", Method(2));
        VerdictCompilations compilations = await _workspace.BuildAsync(
            _workspace.Invocation("A", "net10.0", ["A/C.cs"]),
            _workspace.Invocation("B", "net10.0", ["B/C.cs"]));
        SymbolKey key = compilations.KeyAt("A/C.cs", 5, 18, ["A"])!;

        VerdictCheckResult result = Assert.Single(compilations.CheckAll([VerdictSource.Entry("CA1822", key.Symbol, key.BodyHash)], static _ => true));

        Assert.Equal(VerdictState.Changed, result.State);
    }

    [Fact]
    public async Task ASourceOverwrittenAfterBuildAsync_IsStillReadFromTheTextTheBuildReadAsync()
    {
        const string Original = "#pragma warning disable CA2000\nnamespace App;\n\ninternal sealed class C\n{\n    internal int M()\n    {\n        return 1;\n    }\n}\n";
        _workspace.Write("App/C.cs", Original);
        VerdictCompilations compilations = await _workspace.BuildAsync(_workspace.Invocation("App", "net10.0", ["App/C.cs"]));
        string expected = VerdictSource.HashOf(VerdictSource.Compile(Original), MethodId);
        _workspace.Write("App/C.cs", Original.Replace("return 1;", "return 99;", StringComparison.Ordinal).Replace("#pragma warning disable CA2000\n", string.Empty, StringComparison.Ordinal));

        SymbolKey? key = compilations.KeyAt("App/C.cs", 6, 18, ["App"]);
        VerdictCheckResult result = Assert.Single(compilations.CheckAll([VerdictSource.Entry("CA1822", MethodId, expected)], static _ => true));
        SuppressionSite site = Assert.Single(compilations.ScanSuppressions(["App/C.cs"]));

        Assert.NotNull(key);
        Assert.Equal(expected, key.BodyHash);
        Assert.NotEqual(expected, VerdictSource.HashOf(VerdictSource.Compile(Original.Replace("return 1;", "return 99;", StringComparison.Ordinal)), MethodId), StringComparer.Ordinal);
        Assert.Equal(VerdictState.Valid, result.State);
        Assert.Equal(("CA2000", 1), (site.RuleId, site.StartLine));
    }

    [Fact]
    public async Task ASourceSharedByTwoInvocations_IsReadOnceSoBothSeeTheSameTextAsync()
    {
        _workspace.Write("Shared/C.cs", Method(1));
        VerdictCompilations compilations = await _workspace.BuildAsync(
            _workspace.Invocation("A", "net10.0", ["Shared/C.cs"]),
            _workspace.Invocation("B", "net10.0", ["Shared/C.cs"]));
        _workspace.Write("Shared/C.cs", Method(2));

        SymbolKey? viaA = compilations.KeyAt("Shared/C.cs", 5, 18, ["A"]);
        SymbolKey? viaB = compilations.KeyAt("Shared/C.cs", 5, 18, ["B"]);

        Assert.NotNull(viaA);
        Assert.Equal(viaA, viaB);
        Assert.Equal(VerdictSource.HashOf(VerdictSource.Compile(Method(1)), MethodId), viaA.BodyHash);
    }

    private static string Method(int result)
        => $"namespace App;\n\ninternal sealed class C\n{{\n    internal int M()\n    {{\n        return {result.ToString(System.Globalization.CultureInfo.InvariantCulture)};\n    }}\n}}\n";

    [Fact]
    public async Task LanguageVersions_WhenEverySourceFileIsMissing_NamesTheVersionOfTheCommandLineAsync()
    {
        CscInvocation invocation = WithLangVersion(_workspace.Invocation("Gone", "net10.0", ["Gone/Missing.cs"]), "9.0");

        VerdictCompilations compilations = await _workspace.BuildAsync(invocation);

        ProjectLanguageVersion row = Assert.Single(compilations.LanguageVersions());
        Assert.Equal(new ProjectLanguageVersion("Gone", "net10.0", "9.0"), row);
    }

    [Fact]
    public async Task LanguageVersions_WithSourceFiles_NamesTheVersionOfTheCommandLineAsync()
    {
        _workspace.Write("App/C.cs", TriviaSource);
        CscInvocation invocation = WithLangVersion(_workspace.Invocation("App", "net10.0", ["App/C.cs"]), "8.0");

        VerdictCompilations compilations = await _workspace.BuildAsync(invocation);

        ProjectLanguageVersion row = Assert.Single(compilations.LanguageVersions());
        Assert.Equal("8.0", row.LanguageVersion);
    }

    // #494 item 2: the census's syntax-only build keeps every tree and each project's command-line language version, and
    // creates no metadata reference at all (the full build creates one per readable /reference).
    [Fact]
    public async Task BuildSyntaxOnly_KeepsTreesAndCommandLineVersions_AndCreatesNoMetadataReferenceAsync()
    {
        _workspace.Write("App/C.cs", TriviaSource);
        CscInvocation invocation = WithLangVersion(_workspace.Invocation("App", "net10.0", ["App/C.cs", "App/Missing.cs"]), "8.0");

        VerdictCompilations full = await _workspace.BuildAsync(invocation);
        VerdictCompilations syntaxOnly = await _workspace.BuildSyntaxOnlyAsync(invocation);

        Assert.NotEmpty(full.All.Single().References);
        Assert.Empty(syntaxOnly.All.Single().References);
        Assert.Equal(full.All.Single().SyntaxTrees.Select(static t => t.FilePath), syntaxOnly.All.Single().SyntaxTrees.Select(static t => t.FilePath), StringComparer.Ordinal);
        Assert.Equal(full.LanguageVersions(), syntaxOnly.LanguageVersions());
        Assert.Equal("8.0", Assert.Single(syntaxOnly.LanguageVersions()).LanguageVersion);
    }

    private static CscInvocation WithLangVersion(CscInvocation invocation, string version)
        => invocation with { Arguments = [.. invocation.Arguments, "/langversion:" + version] };
}
