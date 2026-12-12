using System.Globalization;

namespace Sy11a.Gate.Tests;

public sealed class RuleKindsTests
{
    private const string Ca2100 = /*lang=json,strict*/ """{"id":"CA2100","kind":"quality","effect":"block","variant":null,"reason":"Security, injection"}""";

    private const string Ide0008 = /*lang=json,strict*/ """{"id":"IDE0008","kind":"consistency","effect":"warn","variant":"var-vs-explicit","reason":"house variant"}""";

    public static TheoryData<string, string, string> Refusals()
    {
        return new()
        {
            { Doc(Ca2100, "42"), "Rule kinds entry 1", "must be a JSON object" },
            { Doc("""{"id":"CA2100","kind":"quality","effect":"block","variant":null}"""), "Rule kinds entry 0 ('CA2100')", "'reason'" },
            { Doc("""{"id":"CA2100","kind":"quality","effect":"block","variant":null,"reason":"r","note":"x"}"""), "Rule kinds entry 0 ('CA2100')", "unknown key 'note'" },
            { Doc("""{"id":"CA2100","kind":"quality","kind":"quality","effect":"block","variant":null,"reason":"r"}"""), "Rule kinds entry 0 ('CA2100')", "key 'kind' appears more than once" },
            { Doc("""{"id":"","kind":"quality","effect":"block","variant":null,"reason":"r"}"""), "Rule kinds entry 0", "key 'id' must be a non-empty string" },
            { Doc("""{"id":"CA2100","kind":"style","effect":"block","variant":null,"reason":"r"}"""), "Rule kinds entry 0 ('CA2100')", "key 'kind' must be 'consistency' or 'quality'" },
            { Doc("""{"id":"CA2100","kind":"quality","effect":"fail","variant":null,"reason":"r"}"""), "Rule kinds entry 0 ('CA2100')", "key 'effect' must be 'block' or 'warn'" },
            { Doc("""{"id":"CA2100","kind":"quality","effect":"block","variant":"","reason":"r"}"""), "Rule kinds entry 0 ('CA2100')", "key 'variant' must be a non-empty string" },
            { Doc("""{"id":"IDE0008","kind":"consistency","effect":"block","variant":null,"reason":"r"}"""), "Rule kinds entry 0 ('IDE0008')", "cannot have effect 'block'" },
            { Doc("""{"id":"IDE0008","kind":"consistency","effect":"warn","variant":"var-vs-explicit","reason":"r","reports":[]}"""), "Rule kinds entry 0 ('IDE0008')", "key 'reports' must be a non-empty array" },
            { Doc("""{"id":"IDE0008","kind":"consistency","effect":"warn","variant":"var-vs-explicit","reason":"r","reports":["var","var"]}"""), "Rule kinds entry 0 ('IDE0008')", "distinct kebab-case" },
            { Doc("""{"id":"IDE0008","kind":"consistency","effect":"warn","variant":"var-vs-explicit","reason":"r","reports":["Var"]}"""), "Rule kinds entry 0 ('IDE0008')", "distinct kebab-case" },
            { Doc("""{"id":"IDE0008","kind":"consistency","effect":"warn","variant":"var-vs-explicit","reason":"r","reports":"var"}"""), "Rule kinds entry 0 ('IDE0008')", "non-empty array" },
            { Doc("""{"id":"CA2100","kind":"quality","effect":"block","variant":null,"reason":"r","reports":["var"]}"""), "Rule kinds entry 0 ('CA2100')", "needs a 'variant' family" },
            { Doc("""{"id":"IDE0008","kind":"consistency","effect":"warn","variant":"var-vs-explicit","reason":"r","noCounter":"has one"}"""), "Rule kinds entry 0 ('IDE0008')", "has a counter" },
            { Doc("""{"id":"CA2007","kind":"consistency","effect":"warn","variant":null,"reason":"r","noCounter":""}"""), "Rule kinds entry 0 ('CA2007')", "key 'noCounter' must be a non-empty string" },
            { Doc("""{"id":"CA2007","kind":"consistency","effect":"warn","variant":null,"reason":"r","noCounter":7}"""), "Rule kinds entry 0 ('CA2007')", "key 'noCounter' must be a non-empty string" },
            { Doc("""{"id":"CA2007","kind":"consistency","effect":"warn","variant":null,"reason":"r","noCounter":"two\nlines"}"""), "Rule kinds entry 0 ('CA2007')", "one line of plain text" },
            { Doc("""{"id":"CA2007","kind":"consistency","effect":"warn","variant":null,"reason":"r","noCounter":"a\u2028b"}"""), "Rule kinds entry 0 ('CA2007')", "one line of plain text" },
            { Doc("""{"id":"CA2007","kind":"consistency","effect":"warn","variant":null,"reason":"r","minCSharp":"10"}"""), "Rule kinds entry 0 ('CA2007')", "key 'minCSharp' must be a positive number" },
            { Doc("""{"id":"CA2007","kind":"consistency","effect":"warn","variant":null,"reason":"r","minCSharp":0}"""), "Rule kinds entry 0 ('CA2007')", "key 'minCSharp' must be a positive number" },
            { Doc("""{"id":"CA2007","kind":"consistency","effect":"warn","variant":null,"reason":"r","minCSharp":-8}"""), "Rule kinds entry 0 ('CA2007')", "key 'minCSharp' must be a positive number" },
            { Doc(Ide0008, Ca2100), "Rule kinds entry 1 ('CA2100')", "ids must strictly increase" },
            { Doc(Ca2100, Ca2100), "Rule kinds entry 1 ('CA2100')", "ids must strictly increase" },
        };
    }

    [Fact]
    public void Parse_AValidDocument_KeepsTheEntriesInFileOrder()
    {
        RuleKinds kinds = RuleKinds.Parse(Doc(Ca2100, Ide0008));

        RuleKindEntry[] expected =
        [
            new("CA2100", RuleKind.Quality, RuleEffect.Block, Variant: null, "Security, injection"),
            new("IDE0008", RuleKind.Consistency, RuleEffect.Warn, "var-vs-explicit", "house variant"),
        ];
        Assert.Equal(expected, kinds.Entries);
    }

    [Fact]
    public void RulesReporting_NamesTheRulesOfTheFamilyWhoseReportsListTheVariant()
    {
        const string Ide0007 = /*lang=json,strict*/ """{"id":"IDE0007","kind":"consistency","effect":"warn","variant":"var-vs-explicit","reason":"r","reports":["explicit"]}""";
        const string Ide0009 = /*lang=json,strict*/ """{"id":"IDE0009","kind":"consistency","effect":"warn","variant":"var-vs-explicit","reason":"r","reports":["explicit","var"]}""";
        RuleKinds kinds = RuleKinds.Parse(Doc(Ide0007, Ide0008, Ide0009));

        Assert.Equal(["IDE0007", "IDE0009"], kinds.RulesReporting("var-vs-explicit", "explicit"));
        Assert.Equal(["IDE0009"], kinds.RulesReporting("var-vs-explicit", "var"));
        Assert.Empty(kinds.RulesReporting("var-vs-explicit", "other"));
        Assert.Empty(kinds.RulesReporting("braces", "explicit"));
        Assert.Equal(["explicit"], kinds.Entries[0].Reports);
        Assert.Null(kinds.Entries[1].Reports);
    }

    // #503 (D-11) and #504 (D-12): the recorded reason for a rule with no variant counter, and the lowest C# version of a rule.
    [Fact]
    public void Parse_NoCounterAndMinCSharp_AreKeptOnTheEntry_AndAbsentOtherwise()
    {
        const string Recorded = /*lang=json,strict*/ """{"id":"CA2007","kind":"consistency","effect":"warn","variant":null,"reason":"house variant (configureawait): x","noCounter":"needs the awaited type","minCSharp":7.3}""";
        RuleKinds kinds = RuleKinds.Parse(Doc(Recorded, Ca2100, Ide0008));

        Assert.True(kinds.TryGet("CA2007", out RuleKindEntry? recorded));
        Assert.Equal(("needs the awaited type", 7.3m), (recorded.NoCounter, recorded.MinCSharp));
        Assert.True(kinds.TryGet("CA2100", out RuleKindEntry? plain));
        Assert.Equal((null, null), (plain.NoCounter, plain.MinCSharp));
    }

    [Fact]
    public void TryGet_EveryListedId_GivesItsEntry()
    {
        RuleKinds kinds = RuleKinds.Parse(Doc(Ca2100, Ide0008));

        Assert.True(kinds.TryGet("CA2100", out RuleKindEntry? block));
        Assert.Equal(RuleKind.Quality, block.Kind);
        Assert.Equal(RuleEffect.Block, block.Effect);
        Assert.Null(block.Variant);
        Assert.True(kinds.TryGet("IDE0008", out RuleKindEntry? variant));
        Assert.Equal(RuleKind.Consistency, variant.Kind);
        Assert.Equal(RuleEffect.Warn, variant.Effect);
        Assert.Equal("var-vs-explicit", variant.Variant);
    }

    [Theory]
    [InlineData("CA9999")]
    [InlineData("ca2100")]
    [InlineData("")]
    public void TryGet_AnUnlistedId_IsFalse(string id)
    {
        RuleKinds kinds = RuleKinds.Parse(Doc(Ca2100, Ide0008));

        Assert.False(kinds.TryGet(id, out RuleKindEntry? entry));
        Assert.Null(entry);
    }

    [Fact]
    public void Parse_AnEmptyArray_HasNoEntries() => Assert.Empty(RuleKinds.Parse("[]").Entries);

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("\"CA2100\"")]
    public void Parse_ARootThatIsNotAnArray_Throws(string json)
    {
        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => RuleKinds.Parse(json));

        Assert.Contains("root must be an array", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Parse_AnInvalidEntry_ThrowsNamingTheEntry(string json, string locator, string detail)
    {
        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => RuleKinds.Parse(json));

        Assert.Contains(locator, exception.Message, StringComparison.Ordinal);
        Assert.Contains(detail, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_Null_Throws() => _ = Assert.Throws<ArgumentNullException>(() => RuleKinds.Parse(null!));

    [Fact]
    public void Embedded_LoadsThePackagePolicyFileOnce()
    {
        RuleKinds embedded = RuleKinds.Embedded;

        Assert.True(embedded.Entries.Count > 800, "the embedded rule-kinds.json has only " + embedded.Entries.Count.ToString(CultureInfo.InvariantCulture) + " entries.");
        Assert.Same(embedded, RuleKinds.Embedded);
        Assert.True(embedded.TryGet("CA2100", out _));
    }

    private static string Doc(params string[] entries) => "[" + string.Join(',', entries) + "]";
}
