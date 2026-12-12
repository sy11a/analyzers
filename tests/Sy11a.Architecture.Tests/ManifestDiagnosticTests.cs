using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Sy11a.Analyzers.Architecture;
using static Sy11a.Architecture.Tests.ManifestHarness;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// SYA0901 through the analyzer: the manifest is an <c>AdditionalText</c> of an in-memory compilation (0003 R-060).
/// </summary>
public sealed class ManifestDiagnosticTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string ReadFixture(string folder, string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "manifests", folder, name));

    public static IEnumerable<TheoryDataRow<string, string>> Cases() => ManifestDiagnosticCases.All();

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task EachProblem_IsReportedAtItsLineAsync(string yaml, string expectedLines)
    {
        ImmutableArray<Diagnostic> found = await AnalyzeAsync(yaml, Token);

        string[] expected = expectedLines.Split('\n');
        string all = string.Join(Environment.NewLine, found.Select(d => Describe(d)));
        Assert.All(found, d => Assert.Equal("SYA0901", d.Id, StringComparer.Ordinal));
        Assert.Equal(expected.Length, found.Length);
        foreach (string entry in expected)
        {
            int bar = entry.IndexOf('|', StringComparison.Ordinal);
            int line = int.Parse(entry[..bar], System.Globalization.CultureInfo.InvariantCulture);
            string fragment = entry[(bar + 1)..];
            Assert.True(
                found.Any(d => LineOf(d) == line && MessageOf(d).Contains(fragment, StringComparison.Ordinal)),
                $"expected '{entry}' among:{Environment.NewLine}{all}");
        }
    }

    [Theory]
    [InlineData("minimal.yaml")]
    [InlineData("full.yaml")]
    [InlineData("clean-architecture.yaml")]
    [InlineData("rules-before-definitions.yaml")]
    [InlineData("reason-quoted-null.yaml")]
    public async Task AValidManifest_ReportsNothingAsync(string fixture)
    {
        ImmutableArray<Diagnostic> found = await AnalyzeAsync(ReadFixture("valid", fixture), Token);

        Assert.Empty(found);
    }

    [Theory]
    [InlineData("/repo/architecture.yaml")]
    [InlineData("architecture.yaml")]
    [InlineData("/repo/src/deep/architecture.yaml")]
    [InlineData("C:\\repo\\architecture.yaml")]
    public async Task TheManifest_IsFoundByFileNameAsync(string path)
    {
        ImmutableArray<Diagnostic> found = await AnalyzeAsync(Token, new ManifestFile(path, ReadFixture("valid", "minimal.yaml")));

        Assert.Empty(found);
    }

    [Theory]
    [InlineData("/repo/Architecture.yaml")]
    [InlineData("/repo/x/architecture.yml")]
    [InlineData("/repo/architecture.yaml.bak")]
    [InlineData("/repo/my-architecture.yaml")]
    [InlineData("/repo/architecture.yaml/other.txt")]
    public async Task AFileWithAnotherName_IsNotTheManifestAsync(string path)
    {
        ImmutableArray<Diagnostic> found = await AnalyzeAsync(Token, new ManifestFile(path, ReadFixture("valid", "minimal.yaml")));

        Diagnostic diagnostic = Assert.Single(found);
        Assert.Equal("SYA0901", diagnostic.Id);
        Assert.Contains("no architecture.yaml found above the project", MessageOf(diagnostic), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoManifest_IsOneProblemWithoutALocationAsync()
    {
        ImmutableArray<Diagnostic> found = await AnalyzeAsync(Token);

        Diagnostic diagnostic = Assert.Single(found);
        Assert.Equal("SYA0901", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(Location.None, diagnostic.Location);
        Assert.Equal("no architecture.yaml found above the project; every repository needs one (0003 R-036)" + FixClauses.Sya0901, MessageOf(diagnostic));
    }

    [Fact]
    public async Task OtherAdditionalFiles_AreIgnoredAsync()
    {
        ImmutableArray<Diagnostic> found = await AnalyzeAsync(
            Token,
            new ManifestFile("/repo/other.txt", "text"),
            new ManifestFile(RepoManifestPath, ReadFixture("valid", "minimal.yaml")));

        Assert.Empty(found);
    }

    [Fact]
    public async Task TwoManifests_AreOneProblemNamingBothPathsAsync()
    {
        string valid = ReadFixture("valid", "minimal.yaml");

        ImmutableArray<Diagnostic> found = await AnalyzeAsync(
            Token,
            new ManifestFile("/repo/a/architecture.yaml", valid),
            new ManifestFile("/repo/b/architecture.yaml", valid));

        Diagnostic diagnostic = Assert.Single(found);
        Assert.Equal("SYA0901", diagnostic.Id);
        Assert.Equal(Location.None, diagnostic.Location);
        Assert.Contains("more than one architecture.yaml", MessageOf(diagnostic), StringComparison.Ordinal);
        Assert.Contains("/repo/a/architecture.yaml", MessageOf(diagnostic), StringComparison.Ordinal);
        Assert.Contains("/repo/b/architecture.yaml", MessageOf(diagnostic), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AYamlSyntaxError_IsOneProblemAtItsPositionAsync()
    {
        ImmutableArray<Diagnostic> found = await AnalyzeAsync(Lines("version: 1", "rules: []", "style: a: b"), Token);

        Diagnostic diagnostic = Assert.Single(found);
        Assert.Equal("SYA0901", diagnostic.Id);
        Assert.Contains("not valid YAML", MessageOf(diagnostic), StringComparison.Ordinal);
        Assert.Equal(2, LineOf(diagnostic));
        Assert.Equal(RepoManifestPath, diagnostic.Location.GetLineSpan().Path);
    }

    [Theory]
    [InlineData("version: 1\nrules: &r [*r]\n")]
    [InlineData("version: 1\nrules:\n  - &a {from: '*', to: [*a], principle: p}\n")]
    [InlineData("version: 1\nrules: []\nstyle: &s clean-architecture\n")]
    [InlineData("version: 1\nrules: []\nx-bomb:\n  l0: &l0 [x, x, x, x, x, x, x, x, x, x]\n  l1: &l1 [*l0, *l0, *l0, *l0, *l0, *l0, *l0, *l0, *l0, *l0]\n")]
    public async Task AnchorsAndAliases_AreOneProblemAndFinishQuicklyAsync(string yaml)
    {
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        ImmutableArray<Diagnostic> found = await AnalyzeAsync(yaml, Token);
        watch.Stop();

        Diagnostic diagnostic = Assert.Single(found);
        Assert.Equal("SYA0901", diagnostic.Id);
        Assert.Contains("anchors and aliases are not supported in the manifest", MessageOf(diagnostic), StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task AnAliasBombNineLevelsDeep_IsOneProblemAndFinishesQuicklyAsync()
    {
        List<string> lines = ["version: 1", "rules: []", "x-bomb:", "  l0: &l0 [x, x, x, x, x, x, x, x, x, x]"];
        for (int level = 1; level <= 9; level++)
        {
            string current = level.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string previous = (level - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            string aliases = string.Join(", ", Enumerable.Repeat("*l" + previous, 10));
            lines.Add("  l" + current + ": &l" + current + " [" + aliases + "]");
        }

        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        ImmutableArray<Diagnostic> found = await AnalyzeAsync(Lines([.. lines]), Token);
        watch.Stop();

        Diagnostic diagnostic = Assert.Single(found);
        Assert.Contains("anchors and aliases are not supported in the manifest", MessageOf(diagnostic), StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task EverythingWrongInOneFile_IsReportedTogetherAsync()
    {
        ImmutableArray<Diagnostic> found = await AnalyzeAsync(
            Lines("version: 2", "bogus: 1", "modules:", "  1bad: [A]", "rules:", "  - from: Nope", "    to: [Nope]", "    principle: Bad_Tag"),
            Token);

        (int Line, string Fragment)[] expected =
        [
            (0, "the 'version' value must be 1"),
            (1, "unknown key 'bogus'"),
            (3, "invalid name '1bad'"),
            (5, "'Nope' is not a layer, a module or '*'"),
            (6, "the rule target 'Nope' names no layer, module or set"),
            (7, "'Bad_Tag' must be a kebab-case tag"),
        ];
        Assert.Equal(expected.Length, found.Length);
        foreach ((int line, string fragment) in expected)
        {
            Assert.Contains(found, d => LineOf(d) == line && MessageOf(d).Contains(fragment, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task AProblem_IsLocatedInTheManifestFileAsync()
    {
        ImmutableArray<Diagnostic> found = await AnalyzeAsync(Lines("version: 1", "rules: []", "bogus: 1"), Token);

        Diagnostic diagnostic = Assert.Single(found);
        FileLinePositionSpan span = diagnostic.Location.GetLineSpan();
        Assert.Equal(RepoManifestPath, span.Path);
        Assert.Equal(2, span.StartLinePosition.Line);
        Assert.Equal(0, span.StartLinePosition.Character);
        Assert.False(diagnostic.Location.IsInSource);
    }

    [Theory]
    [InlineData("@dotnet-core")]
    [InlineData("@dotnet-host")]
    public async Task EachPackagedSetAlone_ResolvesAsync(string set)
    {
        ImmutableArray<Diagnostic> found = await AnalyzeAsync(
            Lines("version: 1", "rules:", "  - from: '*'", $"    to: ['{set}', 'N:Acme.*']", "    principle: p"),
            Token);

        Assert.Empty(found);
    }

    [Fact]
    public void TheDescriptor_IsAnErrorOnByDefaultAtCompilationEnd()
    {
        DiagnosticDescriptor descriptor = Assert.Single(new ArchitectureManifestAnalyzer().SupportedDiagnostics);

        Assert.Equal("SYA0901", descriptor.Id, StringComparer.Ordinal);
        Assert.Equal("Architecture", descriptor.Category, StringComparer.Ordinal);
        Assert.Equal("The architecture manifest is missing or invalid", descriptor.Title.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(DiagnosticSeverity.Error, descriptor.DefaultSeverity);
        Assert.True(descriptor.IsEnabledByDefault);
        Assert.Contains(WellKnownDiagnosticTags.CompilationEnd, descriptor.CustomTags, StringComparer.Ordinal);
    }

    [Fact]
    public void ManifestIsValid_IsTheGateForTheOtherRules()
    {
        Microsoft.CodeAnalysis.CSharp.CSharpCompilation compilation = CreateCompilation();
        ImmutableArray<AdditionalText> valid = [new ManifestFile(RepoManifestPath, ReadFixture("valid", "full.yaml"))];
        ImmutableArray<AdditionalText> invalid = [new ManifestFile(RepoManifestPath, "version: 2\nrules: []\n")];
        ImmutableArray<AdditionalText> none = [];

        ArchitectureAnalysisResult ok = ArchitectureAnalysis.Get(compilation, valid, Token);
        Assert.True(ok.ManifestIsValid);
        Assert.NotNull(ok.Manifest);
        Assert.Empty(ok.Diagnostics);

        ArchitectureAnalysisResult bad = ArchitectureAnalysis.Get(CreateCompilation(), invalid, Token);
        Assert.False(bad.ManifestIsValid);
        Assert.Null(bad.Manifest);
        _ = Assert.Single(bad.Diagnostics);

        ArchitectureAnalysisResult missing = ArchitectureAnalysis.Get(CreateCompilation(), none, Token);
        Assert.False(missing.ManifestIsValid);
        _ = Assert.Single(missing.Diagnostics);
    }
}
