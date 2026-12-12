using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using static Sy11a.Architecture.Tests.ManifestHarness;
using static Sy11a.Architecture.Tests.ShapeHarness;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// <c>shape_debt</c> and SYA0205 through the analyzer: an entry silences only its own rule on its own symbol, and a stale entry is reported
/// at its line in architecture.yaml (0005 step 4, R-032, R-070).
/// </summary>
public sealed class ShapeDebtTests
{
    private const string Shapes = "[aggregate, value-object]";

    // Three findings: SYA0201 on Open, SYA0202 on X and on Y.
    private const string Open = """
        namespace N;
        public record Open : IValueObject
        {
            public int X { get; set; }
            public int Y { get; set; }
        }
        """;

    private const string Basket = """
        using System.Collections.Generic;
        namespace N;
        public class Basket : IAggregateRoot
        {
            public List<string> Items { get; set; } = new();
        }
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The findings are the expected ones plus one SYA0205, which must be this stale entry.
    private static void AssertStale(ImmutableArray<Diagnostic> found, string[] expected, string symbol, string rule, string note, int line)
    {
        Assert.Equal(Sorted([.. expected, "SYA0205 architecture.yaml"]), Summaries(found));
        AssertManifestError(
            found.Single(d => d.Id is "SYA0205"),
            "SYA0205",
            $"the shape debt of '{symbol}' for {rule} in architecture.yaml is stale: {note}{FixClauses.Sya0205}",
            line);
    }

    // ---- an entry silences only its own symbol and rule ----

    [Fact]
    public async Task WithoutDebt_EveryFindingIsReportedAsync()
    {
        ImmutableArray<Diagnostic> found = await ShapeHarness.RunAsync(Manifest(Shapes), Open, Token);

        Assert.Equal(Sorted("SYA0201 Open", "SYA0202 X", "SYA0202 Y"), Summaries(found));
    }

    [Theory]
    [InlineData("T:N.Open", "SYA0201", "SYA0202 X|SYA0202 Y")]
    [InlineData("P:N.Open.X", "SYA0202", "SYA0201 Open|SYA0202 Y")]
    public async Task AnEntry_SilencesThatRuleOnThatSymbolOnlyAsync(string symbol, string rule, string expected)
    {
        ImmutableArray<Diagnostic> found = await ShapeHarness.RunAsync(Manifest(Shapes, Entry(Project, symbol, rule)), Open, Token);

        Assert.Equal(Sorted(expected.Split('|')), Summaries(found));
    }

    [Fact]
    public async Task EveryFindingWithAnEntry_LeavesNothingAsync()
    {
        string yaml = Manifest(
            Shapes,
            Entry(Project, "T:N.Open", "SYA0201"),
            Entry(Project, "P:N.Open.X", "SYA0202"),
            Entry(Project, "P:N.Open.Y", "SYA0202"));

        ImmutableArray<Diagnostic> found = await ShapeHarness.RunAsync(yaml, Open, Token);

        Assert.Empty(found);
    }

    [Theory]
    [InlineData("SYA0204", "SYA0203 Items")]
    [InlineData("SYA0203", "SYA0204 Items")]
    public async Task AnEntryForOneRuleOfAMember_LeavesTheOtherRuleOfThatMemberAsync(string silenced, string expected)
    {
        ImmutableArray<Diagnostic> found = await ShapeHarness.RunAsync(Manifest("[aggregate]", Entry(Project, "P:N.Basket.Items", silenced)), Basket, Token);

        Assert.Equal(Sorted(expected), Summaries(found));
    }

    [Fact]
    public async Task AnEntryForTheRightSymbolButAnotherRule_SilencesNothingAndIsStaleAsync()
    {
        string yaml = Manifest(Shapes, Entry(Project, "T:N.Open", "SYA0202"));

        ImmutableArray<Diagnostic> found = await ShapeHarness.RunAsync(yaml, Open, Token);

        AssertStale(found, ["SYA0201 Open", "SYA0202 X", "SYA0202 Y"], "T:N.Open", "SYA0202", "the symbol no longer breaks this rule", line: 7);
    }

    // ---- SYA0205 ----

    // An optional live entry comes first, so the stale one is located at its own line among several.
    [Theory]
    [InlineData("namespace N;", "", "T:N.Gone", "the symbol no longer exists", 7, "")]
    [InlineData("namespace N; public sealed record Fine : IValueObject;", "", "T:N.Fine", "the symbol no longer breaks this rule", 7, "")]
    [InlineData(Open, "T:N.Open", "T:N.Gone", "the symbol no longer exists", 10, "SYA0202 X|SYA0202 Y")]
    public async Task AStaleSya0201Entry_IsSya0205AtItsOwnLineAsync(string source, string live, string stale, string note, int line, string expected)
    {
        string[][] entries = live.Length is 0 ? [Entry(Project, stale, "SYA0201")] : [Entry(Project, live, "SYA0201"), Entry(Project, stale, "SYA0201")];
        string yaml = Manifest(Shapes, entries);

        ImmutableArray<Diagnostic> found = await ShapeHarness.RunAsync(yaml, source, Token);

        AssertStale(found, expected.Length is 0 ? [] : expected.Split('|'), stale, "SYA0201", note, line);
    }

    [Fact]
    public async Task AnEntryOfAnotherProject_IsIgnoredAsync()
    {
        string yaml = Manifest(
            Shapes,
            Entry("Other", "T:N.Open", "SYA0201"),
            Entry("Other", "T:N.Gone", "SYA0201"),
            Entry("sample", "T:N.AlsoGone", "SYA0201"));

        ImmutableArray<Diagnostic> found = await ShapeHarness.RunAsync(yaml, Open, Token);

        Assert.Equal(Sorted("SYA0201 Open", "SYA0202 X", "SYA0202 Y"), Summaries(found));
    }

    [Fact]
    public async Task WithNoShapedLayer_AnEntryOfThisProjectIsStaleAsync()
    {
        string yaml = Lines("version: 1", "layers:", "  Domain:", "    namespaces: [N]", "rules: []", "shape_debt:", "  - project: Sample", "    symbol: 'T:N.Open'", "    rule: SYA0201");

        ImmutableArray<Diagnostic> found = await ShapeHarness.RunAsync(yaml, Open, Token);

        AssertStale(found, [], "T:N.Open", "SYA0201", "the symbol no longer breaks this rule", line: 6);
    }

    [Theory]
    [InlineData("version: 1\nlayers:\n  Domain:\n    namespaces: [N]\nrules: []\n")]
    [InlineData("version: 1\nrules: []\nshape_debt:\n  - project: Other\n    symbol: 'T:N.Gone'\n    rule: SYA0201\n")]
    public async Task WithNoShapedLayer_NothingRunsAndAnEntryOfAnotherProjectIsIgnoredAsync(string yaml)
    {
        ImmutableArray<Diagnostic> found = await ShapeHarness.RunAsync(yaml, Open, Token);

        Assert.Empty(found);
    }
}
