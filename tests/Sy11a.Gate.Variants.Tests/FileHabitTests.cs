using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Gate.Variants.Tests;

// Case 0006 R-044 (step 4 S4): the per-file habit judge. The base text decides the file's variant (one variant at or
// above the share), the head sites on changed lines are the droppable sites, and those whose variant differs from the
// file's are the deviations. Spans are 1-based. In every source below, statement or member N sits on line N + 4.
public sealed class FileHabitTests
{
    private const double Share = 0.80;

    private static readonly VariantCounter[] _varVsExplicit = [new VarVsExplicitCounter()];

    private static readonly VariantCounter[] _fieldPrefix = [new FieldPrefixCounter()];

    private static readonly VariantCounter[] _braces = [new BracesCounter()];

    [Fact]
    public void AFileAt90PercentExplicit_HoldsExplicit_AndAChangedVarLineIsADeviation()
    {
        string baseText = Method([.. Explicit(9), .. Var(1)]);
        string headText = Method([Var(1)[0], .. Explicit(9)[1..], Var(1)[0]]);

        FileHabitFamily family = Assert.Single(Judge(baseText, headText, static line => line is 5, _varVsExplicit));

        Assert.Equal("var-vs-explicit", family.Family);
        Assert.Equal(["IDE0007", "IDE0008"], family.RuleIds);
        Assert.Equal("IDE0007", family.FirstRuleId);
        Assert.Equal("explicit", family.Variant);
        Assert.Equal(0.9, family.Share, 6);
        HabitSpan expected = new(5, 9, 5, 12);
        Assert.Equal([expected], family.DroppableSites);
        Assert.Equal([new FileHabitDeviation("var", expected)], family.Deviations);
    }

    [Fact]
    public void AChangedLineWithTheFilesVariant_IsDroppable_AndNoDeviation()
    {
        string baseText = Method([.. Explicit(9), .. Var(1)]);
        string headText = Method([Explicit(1, "z")[0], .. Explicit(9)[1..], Var(1)[0]]);

        FileHabitFamily family = Assert.Single(Judge(baseText, headText, static line => line is 5, _varVsExplicit));

        Assert.Equal([new HabitSpan(5, 9, 5, 15)], family.DroppableSites);
        Assert.Empty(family.Deviations);
    }

    // The counter skips `var x = Compute();` (the initializer shows no type): a changed line holding it gives the family
    // no droppable site, so the lint has nothing to drop an IDE0008 there for.
    [Fact]
    public void AnUncountedVarOnAChangedLine_IsNeitherDroppableNorADeviation()
    {
        string baseText = Method([.. Explicit(9), .. Var(1)]);
        string headText = Method(["var x = Compute();", .. Explicit(9)[1..], Var(1)[0]]);

        FileHabitFamily family = Assert.Single(Judge(baseText, headText, static line => line is 5, _varVsExplicit));

        Assert.Equal("explicit", family.Variant);
        Assert.Empty(family.DroppableSites);
        Assert.Empty(family.Deviations);
    }

    // The braces family's site is the owning keyword: `if` on 5:9-5:11, `else` on 6:9-6:13.
    [Fact]
    public void ABracesSiteOnAChangedLine_IsTheOwningKeyword()
    {
        string baseText = Method([.. Enumerable.Repeat("if (a) { M(); }", 5)]);
        string headText = Method(["if (a) M();", "else { M(); }", .. Enumerable.Repeat("if (a) { M(); }", 4)]);

        FileHabitFamily family = Assert.Single(Judge(baseText, headText, static line => line is 5 or 6, _braces));

        Assert.Equal(("braces", "IDE0011", "always"), (family.Family, family.FirstRuleId, family.Variant));
        Assert.Equal(["IDE0011", "RCS1002", "RCS1002FadeOut", "RCS1004", "RCS1004FadeOut"], family.RuleIds);
        Assert.Equal([new HabitSpan(5, 9, 5, 11), new HabitSpan(6, 9, 6, 13)], family.DroppableSites);
        Assert.Equal([new FileHabitDeviation("omitted", new HabitSpan(5, 9, 5, 11))], family.Deviations);
    }

    [Fact]
    public void AFileAt60Percent_HasNoRow_AndFollowsTheHouse()
    {
        string baseText = Method([.. Explicit(6), .. Var(4)]);
        string headText = Method([.. Var(10)]);

        Assert.Empty(Judge(baseText, headText, static _ => true, _varVsExplicit));
    }

    [Fact]
    public void AFileAtExactly80Percent_HoldsTheLeader()
    {
        string baseText = Method([.. Var(8), .. Explicit(2)]);

        FileHabitFamily family = Assert.Single(Judge(baseText, baseText, static _ => false, _varVsExplicit));

        Assert.Equal("var", family.Variant);
        Assert.Equal(0.8, family.Share, 6);
        Assert.Empty(family.DroppableSites);
        Assert.Empty(family.Deviations);
    }

    [Fact]
    public void ABaseWithoutSites_HasNoRow()
    {
        string baseText = Method(["M();"]);
        string headText = Method([.. Var(3)]);

        Assert.Empty(Judge(baseText, headText, static _ => true, _varVsExplicit));
    }

    [Fact]
    public void DeviationsOnUnchangedLines_AreIgnored()
    {
        string baseText = Method([.. Explicit(10)]);
        string headText = Method([.. Var(3), .. Explicit(7)]);

        FileHabitFamily family = Assert.Single(Judge(baseText, headText, static line => line is 6, _varVsExplicit));

        Assert.Equal(1.0, family.Share, 6);
        Assert.Equal([new FileHabitDeviation("var", new HabitSpan(6, 9, 6, 12))], family.Deviations);
        Assert.Equal([new HabitSpan(6, 9, 6, 12)], family.DroppableSites);
    }

    [Fact]
    public void ASiteOverSeveralLines_IsOnAChangedLineWhenAnyOfItsLinesIs_WithA1BasedSpan()
    {
        string baseText = Method([.. Var(10)]);
        string headText = Method([
            "System.Collections.Generic.Dictionary<string,",
            "    int> d = new System.Collections.Generic.Dictionary<string, int>();",
            .. Var(9),
        ]);

        FileHabitFamily family = Assert.Single(Judge(baseText, headText, static line => line is 6, _varVsExplicit));

        FileHabitDeviation deviation = Assert.Single(family.Deviations);
        Assert.Equal("explicit", deviation.Variant);
        Assert.Equal(new HabitSpan(5, 9, 6, 17), deviation.Span);
    }

    [Fact]
    public void ATieAtAShareOfHalf_GoesToTheOrdinallyFirstVariant()
    {
        string baseText = Method([.. Var(2), .. Explicit(2)]);

        FileHabitFamily family = Assert.Single(Judge(baseText, baseText, static _ => false, _varVsExplicit, 0.5));

        Assert.Equal(("explicit", 0.5), (family.Variant, family.Share));
    }

    [Fact]
    public void ACounterWithoutRuleIds_HasNoRow_AndTheOthersKeepTheirOrder()
    {
        string source = Fields("_a", "_b", "_c", "_d", "_e") + Method([.. Var(5)]);
        VariantCounter[] counters = [new FieldPrefixCounter(), new RuleFreeCounter(), new VarVsExplicitCounter()];

        IReadOnlyList<FileHabitFamily> families = Judge(source, source, static _ => false, counters);

        Assert.Equal("field-prefix var-vs-explicit", string.Join(' ', families.Select(static f => f.Family)));
    }

    [Theory]
    [InlineData("_count", true)]
    [InlineData("_Count", false)]
    [InlineData("__x", false)]
    [InlineData("_1", false)]
    [InlineData("_", false)]
    public void AnUnderscoreFieldOnAChangedLine_IsDroppableOnlyWhenItsRestStartsLowercase(string name, bool droppable)
    {
        string baseText = Fields("_a", "_b", "_c", "_d", "_e");
        string headText = Fields(name, "_b", "_c", "_d", "_e");

        FileHabitFamily family = Assert.Single(Judge(baseText, headText, static line => line is 5, _fieldPrefix));

        Assert.Equal("underscore", family.Variant);
        HabitSpan span = new(5, 17, 5, 17 + name.Length);
        HabitSpan[] expected = droppable ? [span] : [];
        Assert.Equal(expected, family.DroppableSites);
        Assert.Empty(family.Deviations);
    }

    [Theory]
    [InlineData("count", true)]
    [InlineData("Count", false)]
    [InlineData("@x", false)]
    public void ANoPrefixFieldOnAChangedLine_IsADeviation_AndDroppableOnlyWhenItStartsLowercase(string name, bool droppable)
    {
        string baseText = Fields("_a", "_b", "_c", "_d", "_e");
        string headText = Fields(name, "_b", "_c", "_d", "_e");

        FileHabitFamily family = Assert.Single(Judge(baseText, headText, static line => line is 5, _fieldPrefix));

        HabitSpan span = new(5, 17, 5, 17 + name.Length);
        HabitSpan[] expected = droppable ? [span] : [];
        Assert.Equal(expected, family.DroppableSites);
        Assert.Equal([new FileHabitDeviation("none", span)], family.Deviations);
    }

    [Fact]
    public void AFieldPrefixSiteOffTheChangedLines_IsNeitherDroppableNorADeviation()
    {
        string baseText = Fields("_a", "_b", "_c", "_d", "_e");
        string headText = Fields("count", "_b", "_c", "_d", "_e");

        FileHabitFamily family = Assert.Single(Judge(baseText, headText, static line => line is 6, _fieldPrefix));

        Assert.Equal([new HabitSpan(6, 17, 6, 19)], family.DroppableSites);
        Assert.Empty(family.Deviations);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.1)]
    [InlineData(1.01)]
    public void AShareOutsideZeroToOne_Throws(double share)
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(
            () => FileHabit.Judge(string.Empty, string.Empty, static _ => false, _varVsExplicit, share, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void AShareOfOne_IsAllowed()
    {
        string baseText = Method([.. Var(3)]);

        Assert.Equal("var", Assert.Single(Judge(baseText, baseText, static _ => false, _varVsExplicit, 1.0)).Variant);
    }

    [Fact]
    public void NullArguments_Throw()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        _ = Assert.Throws<ArgumentNullException>(() => FileHabit.Judge(null!, string.Empty, static _ => false, _varVsExplicit, Share, ct));
        _ = Assert.Throws<ArgumentNullException>(() => FileHabit.Judge(string.Empty, null!, static _ => false, _varVsExplicit, Share, ct));
        _ = Assert.Throws<ArgumentNullException>(() => FileHabit.Judge(string.Empty, string.Empty, null!, _varVsExplicit, Share, ct));
        _ = Assert.Throws<ArgumentNullException>(() => FileHabit.Judge(string.Empty, string.Empty, static _ => false, null!, Share, ct));
    }

    [Fact]
    public void ACancelledToken_Throws()
    {
        using CancellationTokenSource cts = new();
        cts.Cancel();
        string source = Method([.. Var(3)]);

        _ = Assert.ThrowsAny<OperationCanceledException>(
            () => FileHabit.Judge(source, source, static _ => false, _varVsExplicit, Share, cts.Token));
    }

    private static IReadOnlyList<FileHabitFamily> Judge(
        string baseText,
        string headText,
        Func<int, bool> isChangedLine,
        IReadOnlyList<VariantCounter> counters,
        double share = Share)
        => FileHabit.Judge(baseText, headText, isChangedLine, counters, share, TestContext.Current.CancellationToken);

    // Statements on lines 5, 6, ...: "class C", "{", "    void M()", "    {" come first.
    private static string Method(string[] statements)
    {
        return "class C\n{\n    void M()\n    {\n"
            + string.Concat(statements.Select(static s => "        " + s + "\n"))
            + "    }\n}\n";
    }

    // Private instance fields on lines 5, 6, ...; each identifier starts at column 17.
    private static string Fields(params string[] names)
    {
        return "class F\n{\n    // fields\n    // below\n"
            + string.Concat(names.Select(static n => "    private int " + n + ";\n"))
            + "}\n";
    }

    private static string[] Explicit(int count, string prefix = "e")
        => [.. Enumerable.Range(1, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"string {prefix}{i} = \"x\";"))];

    private static string[] Var(int count)
        => [.. Enumerable.Range(1, count).Select(static i => string.Create(CultureInfo.InvariantCulture, $"var v{i} = \"x\";"))];

    // A counter that names no rule: the judge skips it whatever its sites are.
    private sealed class RuleFreeCounter() : VariantCounter("rule-free", [], ["any"])
    {
        protected override IEnumerable<VariantSite> SitesOf(SyntaxNode node)
        {
            return node is ClassDeclarationSyntax declaration
                ? [new VariantSite("any", declaration.Identifier.Span)]
                : [];
        }
    }
}
