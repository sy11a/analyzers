using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture;
using Sy11a.Analyzers.Architecture.Manifest;
using static Sy11a.Architecture.Tests.ManifestHarness;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// Where the model and the problems point (line and column, 0-based), the nesting limit, and the per-compilation memo.
/// </summary>
public sealed class ManifestSpanTests
{
    private const string ManifestPath = "some/dir/architecture.yaml";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static ManifestParseResult Parse(string yaml) => ManifestParser.Parse(ManifestPath, SourceText.From(yaml));

    private static ManifestProblem Single(string yaml)
    {
        ManifestParseResult result = Parse(yaml);
        Assert.False(result.Success);
        return Assert.Single(result.Problems);
    }

    [Fact]
    public void TheModel_KnowsItsPathAndWhereEveryRuleTargetAndDebtEntryStarts()
    {
        ManifestParseResult result = Parse(Lines(
            "version: 1",
            "layers:",
            "  L:",
            "    namespaces: [A]",
            "rules:",
            "  - from: L",
            "    to: [\"N:A.B\", \"@dotnet-core\"]",
            "    principle: p",
            "metric_debt:",
            "  - project: P",
            "    symbol: \"T:A\"",
            "    class_coupling: 1"));

        Assert.True(result.Success, string.Join(';', result.Problems.Select(p => p.Message)));
        ArchitectureManifest manifest = Assert.IsType<ArchitectureManifest>(result.Manifest);
        Assert.Equal(ManifestPath, manifest.Path, StringComparer.Ordinal);

        ManifestRule rule = Assert.Single(manifest.Rules);
        Assert.Equal(new LinePosition(5, 4), rule.Span.Start);
        Assert.Equal(2, rule.To.Length);
        Assert.Equal(new LinePosition(6, 9), rule.To[0].Span.Start);
        Assert.Equal(new LinePosition(6, 18), rule.To[1].Span.Start);
        Assert.Equal(6, rule.To[1].Span.End.Line);

        MetricDebtEntry debt = Assert.Single(manifest.MetricDebt);
        Assert.Equal(new LinePosition(9, 4), debt.Span.Start);
        Assert.Equal(new LinePosition(11, 21), debt.Span.End);
        Assert.Equal(new LinePosition(7, 16), rule.Span.End);
    }

    [Fact]
    public void AnUnknownKey_IsLocatedOnTheKey()
    {
        ManifestProblem inRule = Single(Lines("version: 1", "rules:", "  - from: '*'", "    to: ['N:A']", "    principle: p", "    zzz: 1"));
        Assert.Equal("unknown key 'zzz'", inRule.Message, StringComparer.Ordinal);
        Assert.Equal(new LinePositionSpan(new LinePosition(5, 4), new LinePosition(5, 7)), inRule.Span);

        ManifestProblem inDebt = Single(Lines("version: 1", "rules: []", "metric_debt:", "  - project: P", "    symbol: 'T:A'", "    class_coupling: 1", "    zzz: 1"));
        Assert.Equal("unknown key 'zzz'", inDebt.Message, StringComparer.Ordinal);
        Assert.Equal(new LinePositionSpan(new LinePosition(6, 4), new LinePosition(6, 7)), inDebt.Span);
    }

    [Fact]
    public void AMissingRequiredKey_IsAZeroWidthSpanAtTheMappingStart()
    {
        ManifestProblem inRule = Single(Lines("version: 1", "rules:", "  - to: ['N:A']", "    principle: p"));
        Assert.Equal("missing required key 'from'", inRule.Message, StringComparer.Ordinal);
        Assert.Equal(new LinePositionSpan(new LinePosition(2, 4), new LinePosition(2, 4)), inRule.Span);

        ManifestProblem inRoot = Single(Lines("rules: []"));
        Assert.Equal("missing required key 'version'", inRoot.Message, StringComparer.Ordinal);
        Assert.Equal(new LinePositionSpan(new LinePosition(0, 0), new LinePosition(0, 0)), inRoot.Span);

        ManifestProblem inLayer = Single(Lines("version: 1", "layers:", "  Domain:", "    deny: ['T:X']", "rules: []"));
        Assert.Equal("missing required key 'namespaces'", inLayer.Message, StringComparer.Ordinal);
        Assert.Equal(new LinePositionSpan(new LinePosition(3, 4), new LinePosition(3, 4)), inLayer.Span);
    }

    [Fact]
    public void TwoYamlDocuments_AreOneProblemAtTheSecond()
    {
        ManifestProblem problem = Single(Lines("version: 1", "rules: []", "---", "version: 1", "rules: []"));

        Assert.Equal("the manifest must be a single YAML document", problem.Message, StringComparer.Ordinal);
        Assert.Equal(2, problem.Span.Start.Line);
    }

    [Theory]
    [InlineData(64)]
    [InlineData(100)]
    public void NestingDeeperThan64Levels_IsOneProblemAndNoCrash(int depth)
    {
        ManifestProblem problem = Single(Lines("version: 1", "rules: " + new string('[', depth) + new string(']', depth)));

        Assert.Equal("the manifest is nested deeper than 64 levels", problem.Message, StringComparer.Ordinal);
    }

    [Fact]
    public void Nesting_AtTheLimit_IsNotReportedAsTooDeep()
    {
        ManifestParseResult result = Parse(Lines("version: 1", "rules: " + new string('[', 63) + new string(']', 63)));

        Assert.DoesNotContain(result.Problems, p => p.Message.Contains("nested deeper", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AFiveThousandLevelFlowSequence_IsOneProblemThroughTheAnalyzerAsync()
    {
        string yaml = Lines("version: 1", "rules: " + new string('[', 5000) + new string(']', 5000));

        ImmutableArray<Diagnostic> found = await AnalyzeAsync(yaml, Token);

        Diagnostic diagnostic = Assert.Single(found);
        Assert.Equal("SYA0901", diagnostic.Id);
        Assert.Contains("nested deeper than 64 levels", MessageOf(diagnostic), StringComparison.Ordinal);
    }

    [Fact]
    public void TheAnalysis_IsMemoisedPerCompilation()
    {
        CSharpCompilation first = CreateCompilation();
        CSharpCompilation second = CreateCompilation();
        ImmutableArray<AdditionalText> files = [new ManifestFile(RepoManifestPath, "version: 1\nrules: []\n")];

        ArchitectureAnalysisResult one = ArchitectureAnalysis.Get(first, files, Token);
        ArchitectureAnalysisResult again = ArchitectureAnalysis.Get(first, files, Token);
        ArchitectureAnalysisResult other = ArchitectureAnalysis.Get(second, files, Token);

        Assert.Same(one, again);
        Assert.NotSame(one, other);
        Assert.True(other.ManifestIsValid);
    }
}
