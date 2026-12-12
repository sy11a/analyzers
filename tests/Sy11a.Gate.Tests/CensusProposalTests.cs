using System.Globalization;
using Sy11a.Gate.Workspace;

namespace Sy11a.Gate.Tests;

public sealed class CensusProposalTests
{
    private const string CensusFile = "2026-10-19.json";
    private const string Commit = "abc1234def";
    private const string Engine = "1.2.3";

    // The rules of the hand-built kinds that need a newer C# than 9.
    private const string NeedsOverNine = "IDE0161 needs C# 10, IDE0300 needs C# 12, IDE0301 needs C# 12";

    private const string OptionsJson = """
        {
          "braces": {"always": {"csharp_prefer_braces": "true"}, "omitted": {"csharp_prefer_braces": "false"}},
          "var-vs-explicit": {
            "explicit": {"csharp_style_var_elsewhere": "false", "csharp_style_var_for_built_in_types": "false"},
            "var": {"csharp_style_var_elsewhere": "true", "csharp_style_var_for_built_in_types": "true"}
          }
        }
        """;

    private static readonly string _kindsJson = "[" + string.Join(
        ",",
        Kind("CA1000", "quality", variant: null, "Design"),
        Kind("CA2007", "consistency", variant: null, "house variant (configureawait): Consider calling ConfigureAwait", "\"noCounter\":\"needs the awaited type\""),
        Kind("IDE0008", "consistency", "var-vs-explicit", "house variant (var-vs-explicit): Use explicit type"),
        Kind("IDE0011", "consistency", "braces", "house variant (braces): Add braces"),
        Kind("IDE0161", "consistency", "namespace-style", "house variant (namespace-style): Use file scoped namespace", "\"minCSharp\":10"),
        Kind("IDE0300", "consistency", variant: null, "Use collection initializer", "\"minCSharp\":12"),
        Kind("IDE0301", "consistency", variant: null, "Use collection expression", "\"minCSharp\":12"),
        Kind("RCS1002", "consistency", "braces", "house variant (braces): Remove braces"),
        Kind("RCS1004", "consistency", "braces", "house variant (braces): Remove braces from if-else")) + "]";

    private static readonly VariantOptions _options = VariantOptions.Parse(OptionsJson);

    private static readonly RuleKinds _kinds = RuleKinds.Parse(_kindsJson);

    // An empty policy leaves out nothing, so the hand-built options keep their meaning.
    private static readonly HousePolicy _noHouse = HousePolicy.Parse(string.Empty);

    // The separators are built from code points: a source escape for U+2028 or U+2029 can end up as the raw character.
    public static TheoryData<string> LineBreakNames()
    {
        return
        [
            "a" + (char)0x000A + "b",
            "a" + (char)0x2028 + "b",
            "a" + (char)0x2029 + "b",
            "a" + (char)0x000D + "b",
            "a" + (char)0x0085 + "b",
        ];
    }

    [Fact]
    public void Render_OneCaseOfEveryRowOfTheK4Table_IsTheGoldenDraft()
    {
        CensusReport census = new(
            [new("IDE0300", 3, 2), new("IDE0301", 12, 4), new("CA1000", 99, 50), new("CA2007", 40, 10)],
            [
                new("Older", "net6.0", "9.0"),
                new("New", "net10.0", "14.0"),
                new("Old", "net48", "7.3"),
                new("Prev", "net10.0", "preview"),
                new("Mid", "net8.0", "12.0"),
            ],
            200,
            [
                new("var-vs-explicit", ["IDE0008"], [new("var", 86), new("explicit", 14)]),
                new("braces", ["IDE0011", "RCS1002", "RCS1004"], [new("always", 55), new("omitted", 45)]),
                new("namespace-style", ["IDE0161"], [new("block-scoped", 0), new("file-scoped", 0)]),
            ]);

        string draft = RenderHand(census);

        string[] expected =
        [
            "# sy11a draft profile from the census (0006 R-033). Advisory: copy it into the profile repository and approve it there (R-041).",
            "# census: 2026-10-19.json",
            "# commit: abc1234def",
            "# engine: 1.2.3",
            string.Empty,
            "# ---- variant options ----",
            "# var-vs-explicit: var 86%, explicit 14%: options set to var, 14% of sites will warn",
            "csharp_style_var_elsewhere = true",
            "# var-vs-explicit: var 86%, explicit 14%: options set to var, 14% of sites will warn",
            "csharp_style_var_for_built_in_types = true",
            string.Empty,
            "# ---- rules ----",
            "# braces: always 55%, omitted 45%",
            "dotnet_diagnostic.IDE0011.severity = none",
            "# 12 findings in 4 files",
            "dotnet_diagnostic.IDE0301.severity = none",
            "# braces: always 55%, omitted 45%",
            "dotnet_diagnostic.RCS1002.severity = none",
            "# braces: always 55%, omitted 45%",
            "dotnet_diagnostic.RCS1004.severity = none",
            string.Empty,
            "# ---- no variant counter (0006 R-031; each rule's reason is recorded in rule-kinds.json, #503) ----",
            "# configureawait: needs the awaited type",
            "dotnet_diagnostic.CA2007.severity = none",
            string.Empty,
            "# ---- projects below a rule's minimum C# version (0006 R-031; the overlay is global, so these rules are not turned off here: edit the profile by hand) ----",
            "# Old (net48): C# 7.3: " + NeedsOverNine,
            "# Older (net6.0): C# 9.0: " + NeedsOverNine,
            string.Empty,
        ];
        Assert.Equal(string.Join('\n', expected), draft, StringComparer.Ordinal);
    }

    [Fact]
    public void Render_TheGoldenDraft_HasNoGlobalHeaderOrSectionAndEveryKeyLineHasACommentAbove()
    {
        string draft = RenderGoldenInput();

        string[] lines = draft.Split('\n');
        Assert.EndsWith("\n", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("\n\n\n", draft, StringComparison.Ordinal);
        Assert.False(draft.EndsWith("\n\n", StringComparison.Ordinal), "the draft ends with a blank line.");
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            Assert.DoesNotContain("is_global", line, StringComparison.Ordinal);
            Assert.DoesNotContain("global_level", line, StringComparison.Ordinal);
            Assert.False(line.TrimStart().StartsWith('[', StringComparison.Ordinal), "a [section] line: " + line);
            if (line.Length is 0 || line.StartsWith('#', StringComparison.Ordinal))
            {
                continue;
            }

            Assert.True(i > 0 && lines[i - 1].StartsWith('#', StringComparison.Ordinal), "no comment directly above: " + line);
        }
    }

    [Theory]
    [InlineData(80, 20, true)]
    [InlineData(4, 1, true)]
    [InlineData(100, 0, true)]
    [InlineData(79, 21, false)]
    [InlineData(799, 201, false)]
    [InlineData(50, 50, false)]
    public void Render_TheEightyPercentLine_IsInclusive(int varSites, int explicitSites, bool options)
    {
        CensusReport census = Census(
            [],
            200,
            new CensusVariant("var-vs-explicit", ["IDE0008"], [new("explicit", explicitSites), new("var", varSites)]));

        string draft = RenderHand(census);

        Assert.Equal(options, draft.Contains("csharp_style_var_elsewhere = true", StringComparison.Ordinal));
        Assert.Equal(!options, draft.Contains("dotnet_diagnostic.IDE0008.severity = none", StringComparison.Ordinal));
    }

    [Fact]
    public void Render_FamilyBelowTheLine_SharesAreInTheReasonSortedByShareThenName()
    {
        CensusReport census = Census(
            [],
            200,
            new CensusVariant("var-vs-explicit", ["IDE0008"], [new("explicit", 45), new("var", 55)]));

        string draft = RenderHand(census);

        Assert.Contains("# var-vs-explicit: var 55%, explicit 45%\ndotnet_diagnostic.IDE0008.severity = none\n", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_TheEmbeddedVarVsExplicitTwins_BothGetANoneLineIde0007First()
    {
        CensusReport census = Census(
            [],
            200,
            WithZeroRowsForEmbeddedFamilies(new CensusVariant("var-vs-explicit", ["IDE0007", "IDE0008"], [new("explicit", 45), new("var", 55)])));

        string draft = CensusProposal.Render(census, RuleKinds.Embedded, _options, _noHouse, CensusFile, Commit, Engine);

        int ide0007 = draft.IndexOf("dotnet_diagnostic.IDE0007.severity = none", StringComparison.Ordinal);
        int ide0008 = draft.IndexOf("dotnet_diagnostic.IDE0008.severity = none", StringComparison.Ordinal);
        Assert.True(ide0007 >= 0);
        Assert.True(ide0008 > ide0007);
    }

    [Fact]
    public void Render_TheEmbeddedVarWins_TurnsIde0007OnAtWarningUnderTheVariantComment_AndLeavesIde0008Alone()
    {
        string draft = RenderEmbeddedVarVsExplicit(varSites: 90, explicitSites: 10);

        Assert.Contains(
            "# var-vs-explicit: var 90%, explicit 10%: options set to var, 10% of sites will warn\n"
            + "dotnet_diagnostic.IDE0007.severity = warning\n",
            draft,
            StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet_diagnostic.IDE0008", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_TheEmbeddedExplicitWins_WritesNoSeverityLineForEitherTwin()
    {
        string draft = RenderEmbeddedVarVsExplicit(varSites: 10, explicitSites: 90);

        Assert.DoesNotContain("dotnet_diagnostic.IDE0007", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet_diagnostic.IDE0008", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_TheEmbeddedBracesOmittedWins_TurnsTheTwinsOnAtWarningUnderTheVariantComment_AndWritesNoIde0011()
    {
        string draft = RenderEmbeddedBraces(alwaysSites: 10, omittedSites: 90);

        const string Comment = "# braces: omitted 90%, always 10%: options set to omitted, 10% of sites will warn\n";
        Assert.Contains(Comment + "csharp_prefer_braces = false\n", draft, StringComparison.Ordinal);
        Assert.Contains(Comment + "dotnet_diagnostic.RCS1002.severity = warning\n", draft, StringComparison.Ordinal);
        Assert.Contains(Comment + "dotnet_diagnostic.RCS1004.severity = warning\n", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("IDE0011", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_TheEmbeddedBracesAlwaysWins_WritesNoBracesBlockAtAll()
    {
        string draft = RenderEmbeddedBraces(alwaysSites: 90, omittedSites: 10);

        Assert.DoesNotContain("csharp_prefer_braces", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("IDE0011", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("RCS1002", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("RCS1004", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_TheEmbeddedBracesBelowTheLine_TurnsEveryBracesRuleOff()
    {
        string draft = RenderEmbeddedBraces(alwaysSites: 55, omittedSites: 45);

        string[] lines = draft.Split('\n');
        foreach (string id in new[] { "IDE0011", "RCS1002", "RCS1002FadeOut", "RCS1004", "RCS1004FadeOut" })
        {
            Assert.Contains("dotnet_diagnostic." + id + ".severity = none", lines, StringComparer.Ordinal);
        }
    }

    [Fact]
    public void Render_TheEmbeddedBracesOmittedWinsDraft_PassesTheProfileGuard()
    {
        string draft = RenderEmbeddedBraces(alwaysSites: 10, omittedSites: 90);

        Assert.Empty(ProfileGuard.Check(draft, RuleKinds.Embedded, ProfileOptions.Embedded, static _ => "error"));
    }

    public static TheoryData<string, string> EmbeddedVariants()
    {
        TheoryData<string, string> data = [];
        foreach (KeyValuePair<string, IReadOnlyDictionary<string, IReadOnlyList<KeyValuePair<string, string>>>> family in VariantOptions.Embedded.Families)
        {
            foreach (string variant in family.Value.Keys)
            {
                data.Add(family.Key, variant);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EmbeddedVariants))]
    public void Render_AWinningEmbeddedVariant_WritesItsOwnSeverityKeysAtWarning_AndNoOtherVariantsOf(string family, string variant)
    {
        IReadOnlyDictionary<string, IReadOnlyList<KeyValuePair<string, string>>> variants = VariantOptions.Embedded.Families[family];
        string[] own = SeverityKeys(variants[variant]);
        string[] others = [.. variants.Where(v => v.Key != variant).SelectMany(v => SeverityKeys(v.Value)).Except(own, StringComparer.Ordinal)];
        string[] ruleIds = [.. RuleKinds.Embedded.Entries.Where(e => e.Variant == family).Select(e => e.Id)];
        CensusReport census = Census(
            [],
            100,
            WithZeroRowsForEmbeddedFamilies(new CensusVariant(family, ruleIds, [.. variants.Keys.Select(v => new CensusVariantCount(v, v == variant ? 100 : 0))])));

        string draft = RenderEmbedded(census);

        string[] lines = draft.Split('\n');
        foreach (string key in own)
        {
            Assert.Contains(key + " = warning", lines, StringComparer.Ordinal);
        }

        foreach (string key in others)
        {
            Assert.DoesNotContain(lines, l => l.StartsWith(key, StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(90, 10, true)]
    [InlineData(10, 90, false)]
    public void Render_TheEmbeddedUsingPlacement_WritesTheOptionOnlyWhenInsideNamespaceWins(int insideSites, int outsideSites, bool written)
    {
        CensusReport census = Census(
            [],
            200,
            WithZeroRowsForEmbeddedFamilies(new CensusVariant("using-placement", ["IDE0065"], [new("inside-namespace", insideSites), new("outside-namespace", outsideSites)])));

        string draft = RenderEmbedded(census);

        Assert.Equal(written, draft.Contains("csharp_using_directive_placement = inside_namespace", StringComparison.Ordinal));
        Assert.DoesNotContain("csharp_using_directive_placement = outside_namespace", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet_diagnostic.IDE0065", draft, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(10, 90, false)]
    [InlineData(90, 10, true)]
    public void Render_TheEmbeddedAccessibilityModifiers_WritesTheExplicitOptionOnlyWhenExplicitWins(int explicitSites, int implicitSites, bool written)
    {
        CensusReport census = Census(
            [],
            200,
            WithZeroRowsForEmbeddedFamilies(new CensusVariant("accessibility-modifiers", ["IDE0040", "RCS1018"], [new("explicit", explicitSites), new("implicit", implicitSites)])));

        string draft = RenderEmbedded(census);

        // The house value is the implicit variant (for_non_interface_members): it writes nothing; the explicit one writes `always`.
        Assert.Equal(written, draft.Contains("dotnet_style_require_accessibility_modifiers = always", StringComparison.Ordinal));
        Assert.DoesNotContain("dotnet_style_require_accessibility_modifiers = for_non_interface_members", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("roslynator_accessibility_modifiers", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet_diagnostic.IDE0040", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet_diagnostic.RCS1018", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_TheEmbeddedVarWinsDraft_PassesTheProfileGuard()
    {
        string draft = RenderEmbeddedVarVsExplicit(varSites: 90, explicitSites: 10);

        Assert.Empty(ProfileGuard.Check(draft, RuleKinds.Embedded, ProfileOptions.Embedded, static _ => "error"));
    }

    [Theory]
    [InlineData(100, 1, 5, false)]
    [InlineData(100, 2, 1, true)]
    [InlineData(100, 1, 6, true)]
    [InlineData(200, 2, 5, false)]
    [InlineData(200, 3, 1, true)]
    [InlineData(1000, 10, 1, false)]
    [InlineData(1000, 11, 1, true)]
    [InlineData(99, 1, 1, true)]
    [InlineData(50, 1, 1, true)]
    [InlineData(1, 1, 1, true)]
    [InlineData(0, 1, 1, true)]
    public void Render_OtherConsistencyRule_IsKeptOnlyAtMostOnePercentOfFilesAndFiveFindings(int csharpFiles, int files, int findings, bool none)
    {
        CensusReport census = Census([new("IDE0300", findings, files)], csharpFiles);

        string draft = RenderHand(census);

        string line = "# " + findings.ToString(CultureInfo.InvariantCulture) + " findings in " + files.ToString(CultureInfo.InvariantCulture)
            + " files\ndotnet_diagnostic.IDE0300.severity = none\n";
        Assert.Equal(none, draft.Contains(line, StringComparison.Ordinal));
        Assert.Equal(none, draft.Contains("dotnet_diagnostic.IDE0300.severity = none", StringComparison.Ordinal));
    }

    [Fact]
    public void Render_OtherConsistencyRuleWithNoCensusRow_HasNoLine()
    {
        string draft = RenderHand(Census([], 1000));

        Assert.DoesNotContain("IDE0300", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("IDE0301", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_InARepositoryBelowOneHundredCSharpFiles_AnyFindingFileExceedsTheShare()
    {
        // maintainer 2026-10-19: one finding file is already more than 1% of fewer than 100 files.
        CensusReport census = Census([new("IDE0300", 1, 1)], 99);

        string draft = RenderHand(census);

        Assert.Contains("# 1 findings in 1 files\ndotnet_diagnostic.IDE0300.severity = none\n", draft, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("house variant: foo")]
    [InlineData("House variant (foo): x")]
    [InlineData("a house variant (foo): x")]
    [InlineData("house variant(foo): x")]
    public void Render_ConsistencyRuleWithNullVariantAndAReasonNotStartingHouseVariantParen_IsAnOtherRule(string reason)
    {
        RuleKinds kinds = RuleKinds.Parse("[" + Kind("IDE0400", "consistency", variant: null, reason) + "]");
        CensusReport census = Census([new("IDE0400", 40, 8)], 100);

        string draft = CensusProposal.Render(census, kinds, _options, _noHouse, CensusFile, Commit, Engine);

        Assert.Contains("# ---- rules ----\n# 40 findings in 8 files\ndotnet_diagnostic.IDE0400.severity = none\n", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("no variant counter yet", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_CounterLessHouseVariantRule_IsListedWhateverTheCensusSaysAboutIt()
    {
        string draft = RenderHand(Census([], 1000));

        Assert.Contains("# configureawait: needs the awaited type\ndotnet_diagnostic.CA2007.severity = none\n", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("# ---- rules ----", draft, StringComparison.Ordinal);
    }

    // #503 (D-11): the draft prints the reason recorded in rule-kinds.json; a rule with none keeps the plain fallback.
    [Fact]
    public void Render_CounterLessHouseVariantRuleWithoutARecordedReason_GetsTheFallbackReason()
    {
        RuleKinds kinds = RuleKinds.Parse("[" + Kind("CA2008", "consistency", variant: null, "house variant (foo): x") + "]");

        string draft = CensusProposal.Render(Census([], 1000), kinds, _options, _noHouse, CensusFile, Commit, Engine);

        Assert.Contains("# foo: no variant counter yet\ndotnet_diagnostic.CA2008.severity = none\n", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_QualityRuleWithManyFindings_HasNoLine()
    {
        CensusReport census = Census([new("CA1000", 5000, 900)], 1000);

        string draft = RenderHand(census);

        Assert.DoesNotContain("CA1000", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_RulesAreSortedByIdAcrossBelowLineFamiliesAndOtherRules_AndOptionBlocksByFamily()
    {
        // The braces family (>= 80%) has no rule line, only options; the below-80% rules of var-vs-explicit interleave
        // with the other rules.
        RuleKinds kinds = RuleKinds.Parse("[" + string.Join(
            ",",
            Kind("AA0001", "consistency", variant: null, "other a"),
            Kind("IDE0008", "consistency", "var-vs-explicit", "house variant (var-vs-explicit): x"),
            Kind("IDE0011", "consistency", "braces", "house variant (braces): x"),
            Kind("IDE0100", "consistency", variant: null, "other b"),
            Kind("IDE0200", "consistency", "var-vs-explicit", "house variant (var-vs-explicit): y"),
            Kind("ZZ0001", "consistency", variant: null, "other c")) + "]");
        CensusReport census = new(
            [new("ZZ0001", 9, 9), new("AA0001", 9, 9), new("IDE0100", 9, 9)],
            [],
            100,
            [
                new("var-vs-explicit", ["IDE0008"], [new("explicit", 5), new("var", 5)]),
                new("braces", ["IDE0011"], [new("always", 9), new("omitted", 1)]),
            ]);

        string draft = CensusProposal.Render(census, kinds, _options, _noHouse, CensusFile, Commit, Engine);

        string[] ids = [.. draft.Split('\n').Where(static l => l.StartsWith("dotnet_diagnostic.", StringComparison.Ordinal)).Select(static l => l.Split('.')[1])];
        Assert.Equal(["AA0001", "IDE0008", "IDE0100", "IDE0200", "ZZ0001"], ids, StringComparer.Ordinal);
        Assert.True(
            draft.IndexOf("csharp_prefer_braces = true", StringComparison.Ordinal) < draft.IndexOf("# ---- rules ----", StringComparison.Ordinal),
            "options come before rules.");
        Assert.DoesNotContain("IDE0011", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_TwoFamiliesAtOrAboveTheLine_OptionBlocksFollowFamilyOrderNotKindsOrder()
    {
        CensusReport census = Census(
            [],
            100,
            new CensusVariant("var-vs-explicit", ["IDE0008"], [new("explicit", 1), new("var", 99)]),
            new CensusVariant("braces", ["IDE0011"], [new("always", 90), new("omitted", 10)]));

        string draft = RenderHand(census);

        Assert.Contains(
            "# ---- variant options ----\n"
            + "# braces: always 90%, omitted 10%: options set to always, 10% of sites will warn\n"
            + "csharp_prefer_braces = true\n"
            + "# var-vs-explicit: var 99%, explicit 1%: options set to var, 1% of sites will warn\n"
            + "csharp_style_var_elsewhere = true\n",
            draft,
            StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(LineBreakNames))]
    public void Render_ProjectNameWithALineBreak_IsOneCommentLineWithAQuestionMark(string name)
    {
        CensusReport census = new([], [new(name, "net48", "7.3")], 10, WithZeroRowsFor(_kinds));

        string draft = RenderHand(census);

        Assert.EndsWith("# a?b (net48): C# 7.3: " + NeedsOverNine + "\n", draft, StringComparison.Ordinal);
        Assert.DoesNotContain(name, draft, StringComparison.Ordinal);
        Assert.Equal(1, draft.Split('\n').Count(static l => l.Contains("net48", StringComparison.Ordinal)));
    }

    [Fact]
    public void Render_ProjectNameWithEveryBreakAndTheTargetFramework_AreSanitisedToo()
    {
        string name = "A" + (char)0x000A + "B" + (char)0x2028 + "C" + (char)0x2029 + "D";
        string framework = "net" + (char)0x2028 + "48";
        CensusReport census = new([], [new(name, framework, "7.3")], 10, WithZeroRowsFor(_kinds));

        string draft = RenderHand(census);

        Assert.EndsWith("\n# A?B?C?D (net?48): C# 7.3: " + NeedsOverNine + "\n", draft, StringComparison.Ordinal);
    }

    // #504 (D-12): a project is listed with each rule whose minimum C# version is above its own, and only those rules.
    [Fact]
    public void Render_AProjectIsListedWithEveryRuleItIsBelowTheMinimumOf_AndNoOthers()
    {
        CensusReport census = new(
            [],
            [
                new("Fourteen", string.Empty, "14.0"),
                new("Preview", string.Empty, "preview"),
                new("Twelve", string.Empty, "12.0"),
                new("Latest", string.Empty, "latest"),
                new("Ten", string.Empty, "10.0"),
                new("Nine", string.Empty, "9.0"),
            ],
            10,
            WithZeroRowsFor(_kinds));

        string draft = RenderHand(census);

        Assert.EndsWith(
            "\n# Nine (): C# 9.0: " + NeedsOverNine + "\n# Ten (): C# 10.0: IDE0300 needs C# 12, IDE0301 needs C# 12\n",
            draft,
            StringComparison.Ordinal);
        foreach (string absent in new[] { "Fourteen", "Preview", "Twelve", "Latest" })
        {
            Assert.DoesNotContain(absent, draft, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Render_WithNoRuleThatHasAMinimumVersion_ThereIsNoProjectSection()
    {
        RuleKinds kinds = RuleKinds.Parse("[" + Kind("IDE0008", "consistency", "var-vs-explicit", "house variant (var-vs-explicit): x") + "]");
        CensusReport census = new([], [new("Old", "net48", "7.3")], 10, WithZeroRowsFor(kinds));

        string draft = CensusProposal.Render(census, kinds, _options, _noHouse, CensusFile, Commit, Engine);

        Assert.DoesNotContain("Old", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("minimum C# version", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_TheRulesOfAProjectAreInRuleIdOrder_WhateverTheKindsOrderAndTheFractionalVersion()
    {
        RuleKinds kinds = RuleKinds.Parse("[" + string.Join(
            ",",
            Kind("AA0001", "consistency", variant: null, "other a", "\"minCSharp\":8"),
            Kind("BB0001", "consistency", variant: null, "other b", "\"minCSharp\":7.3"),
            Kind("CC0001", "consistency", variant: null, "other c", "\"minCSharp\":9")) + "]");
        CensusReport census = new([], [new("P", "net48", "7.2")], 10, WithZeroRowsFor(kinds));

        string draft = CensusProposal.Render(census, kinds, _options, _noHouse, CensusFile, Commit, Engine);

        Assert.EndsWith("\n# P (net48): C# 7.2: AA0001 needs C# 8, BB0001 needs C# 7.3, CC0001 needs C# 9\n", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_TwiceOnTheSameInput_IsIdentical_AndDoesNotDependOnTheCensusListOrder()
    {
        CensusReport census = GoldenInput();
        CensusReport reversed = new(
            [.. census.Rules.Reverse()],
            [.. census.Projects.Reverse()],
            census.CSharpFiles,
            [.. census.Variants.Reverse().Select(static v => new CensusVariant(v.Family, v.RuleIds, [.. v.Counts.Reverse()]))]);

        string first = RenderHand(census);
        string second = RenderHand(census);
        string third = RenderHand(reversed);

        Assert.Equal(first, second, StringComparer.Ordinal);
        Assert.Equal(first, third, StringComparer.Ordinal);
    }

    [Fact]
    public void Render_AWinningVariantNoOptionExpresses_TurnsTheFamilyRulesOff_WithTheVariantInTheComment()
    {
        VariantOptions noVar = VariantOptions.Parse("""{"var-vs-explicit":{"explicit":{"csharp_style_var_elsewhere":"false"}}}""");

        string draft = RenderVarVsExplicit(noVar, varSites: 90, explicitSites: 10);

        Assert.Contains(
            "# var-vs-explicit: var 90%, explicit 10%: no option expresses var, rules off\ndotnet_diagnostic.IDE0008.severity = none\n",
            draft,
            StringComparison.Ordinal);
        Assert.DoesNotContain("csharp_style_var_elsewhere", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_AWinningVariantOfAFamilyAbsentFromTheOptions_IsInvalidOperation_NamingTheFamilyAndVariant()
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => RenderVarVsExplicit(VariantOptions.Parse("{}"), varSites: 90, explicitSites: 10));

        Assert.Contains("var-vs-explicit", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'var'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_TheEmbeddedPredefinedTypesFrameworkWinning_TurnsRcs1013Off_AndWritesNoOption()
    {
        string draft = RenderEmbeddedPredefinedTypes(frameworkSites: 90, predefinedSites: 10);

        Assert.Contains(
            "# predefined-types: framework 90%, predefined 10%: no option expresses framework, rules off\n",
            draft,
            StringComparison.Ordinal);
        Assert.Contains("dotnet_diagnostic.RCS1013.severity = none", draft.Split('\n'), StringComparer.Ordinal);
        Assert.DoesNotContain("dotnet_style_predefined_type", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_TheEmbeddedPredefinedTypesPredefinedWinning_WritesNothingForTheFamily()
    {
        string draft = RenderEmbeddedPredefinedTypes(frameworkSites: 10, predefinedSites: 90);

        Assert.DoesNotContain("predefined-types", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("RCS1013", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_MissingOptionsForAFamilyBelowTheLine_DoesNotThrow()
    {
        CensusReport census = Census([], 100, new CensusVariant("var-vs-explicit", ["IDE0008"], [new("explicit", 50), new("var", 50)]));

        string draft = CensusProposal.Render(census, _kinds, VariantOptions.Parse("{}"), _noHouse, CensusFile, Commit, Engine);

        Assert.Contains("dotnet_diagnostic.IDE0008.severity = none", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_NullArguments_AreRefused()
    {
        CensusReport census = Census([], 1);

        _ = Assert.Throws<ArgumentNullException>(() => RenderHand(null!));
        _ = Assert.Throws<ArgumentNullException>(() => CensusProposal.Render(census, null!, _options, _noHouse, CensusFile, Commit, Engine));
        _ = Assert.Throws<ArgumentNullException>(() => CensusProposal.Render(census, _kinds, null!, _noHouse, CensusFile, Commit, Engine));
        _ = Assert.Throws<ArgumentNullException>(() => CensusProposal.Render(census, _kinds, _options, null!, CensusFile, Commit, Engine));
        _ = Assert.Throws<ArgumentNullException>(() => CensusProposal.Render(census, _kinds, _options, _noHouse, null!, Commit, Engine));
        _ = Assert.Throws<ArgumentNullException>(() => CensusProposal.Render(census, _kinds, _options, _noHouse, CensusFile, null!, Engine));
        _ = Assert.Throws<ArgumentNullException>(() => CensusProposal.Render(census, _kinds, _options, _noHouse, CensusFile, Commit, null!));
    }

    [Fact]
    public void Render_TheHouseVariantsWinning_WritesNoOptionBlockForEitherFamily()
    {
        CensusReport census = Census(
            [],
            200,
            WithZeroRowsForEmbeddedFamilies(
                new CensusVariant("var-vs-explicit", ["IDE0007", "IDE0008"], [new("explicit", 90), new("var", 10)]),
                new CensusVariant("braces", ["IDE0011"], [new("always", 90), new("omitted", 10)])));

        string draft = RenderEmbedded(census);

        Assert.DoesNotContain("csharp_style_var_", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("csharp_prefer_braces", draft, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_TheEmbeddedVarWins_WritesAllThreeVarOptionsAndIde0007AtWarning()
    {
        CensusReport census = Census(
            [],
            200,
            WithZeroRowsForEmbeddedFamilies(new CensusVariant("var-vs-explicit", ["IDE0007", "IDE0008"], [new("explicit", 10), new("var", 90)])));

        string[] lines = RenderEmbedded(census).Split('\n');

        Assert.Contains("csharp_style_var_elsewhere = true", lines, StringComparer.Ordinal);
        Assert.Contains("csharp_style_var_for_built_in_types = true", lines, StringComparer.Ordinal);
        Assert.Contains("csharp_style_var_when_type_is_apparent = true", lines, StringComparer.Ordinal);
        Assert.Contains("dotnet_diagnostic.IDE0007.severity = warning", lines, StringComparer.Ordinal);
    }

    [Fact]
    public void Render_AWinningVariantWithTwoOptionsOfWhichTheHousePolicyMatchesOne_WritesOnlyTheOther()
    {
        VariantOptions options = VariantOptions.Parse(
            """{"fam":{"a":{"opt_one":"True","opt_two":"x"},"b":{"opt_one":"false","opt_two":"y"}}}""");
        RuleKinds kinds = RuleKinds.Parse("[" + Kind("ZZ0100", "consistency", "fam", "house variant (fam): x") + "]");
        HousePolicy house = HousePolicy.Parse("OPT_ONE = true\nopt_two = other\n");
        CensusReport census = Census([], 100, new CensusVariant("fam", ["ZZ0100"], [new("a", 90), new("b", 10)]));

        string[] lines = CensusProposal.Render(census, kinds, options, house, CensusFile, Commit, Engine).Split('\n');

        Assert.DoesNotContain(lines, static l => l.StartsWith("opt_one", StringComparison.Ordinal));
        Assert.Contains("opt_two = x", lines, StringComparer.Ordinal);
    }

    [Fact]
    public void Render_AVariantFamilyWithNoCensusRow_Throws()
    {
        RuleKinds kinds = RuleKinds.Parse("[" + Kind("ZZ0100", "consistency", "new-family", "house variant (new-family): x") + "]");

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => CensusProposal.Render(new CensusReport([], [], 100, []), kinds, _options, _noHouse, CensusFile, Commit, Engine));

        Assert.Contains("ZZ0100", ex.Message, StringComparison.Ordinal);
        Assert.Contains("new-family", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_AVariantFamilyWithACensusRowOfZeroSites_GetsNoLine()
    {
        RuleKinds kinds = RuleKinds.Parse("[" + Kind("ZZ0100", "consistency", "new-family", "house variant (new-family): x") + "]");
        CensusReport census = Census([], 100, new CensusVariant("new-family", ["ZZ0100"], [new("a", 0), new("b", 0)]));

        string draft = CensusProposal.Render(census, kinds, _options, _noHouse, CensusFile, Commit, Engine);

        Assert.DoesNotContain("ZZ0100", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("no variant counter yet", draft, StringComparison.Ordinal);
    }

    private static string RenderHand(CensusReport census)
        => CensusProposal.Render(census, _kinds, _options, _noHouse, CensusFile, Commit, Engine);

    private static string RenderEmbedded(CensusReport census)
        => CensusProposal.Render(census, RuleKinds.Embedded, VariantOptions.Embedded, HousePolicy.Embedded, CensusFile, Commit, Engine);

    private static string Kind(string id, string kind, string? variant, string reason, string? extraMembers = null)
    {
        string variantJson = variant is null ? "null" : "\"" + variant + "\"";
        string extra = extraMembers is null ? string.Empty : "," + extraMembers;
        return $$"""{"id":"{{id}}","kind":"{{kind}}","effect":"warn","variant":{{variantJson}},"reason":"{{reason}}"{{extra}}}""";
    }

    private static string[] SeverityKeys(IReadOnlyList<KeyValuePair<string, string>> options)
        => [.. options.Select(static o => o.Key).Where(static k => k.StartsWith("dotnet_diagnostic.", StringComparison.Ordinal))];

    private static string RenderEmbeddedVarVsExplicit(int varSites, int explicitSites)
    {
        CensusReport census = Census(
            [],
            200,
            WithZeroRowsForEmbeddedFamilies(new CensusVariant("var-vs-explicit", ["IDE0007", "IDE0008"], [new("explicit", explicitSites), new("var", varSites)])));

        return RenderEmbedded(census);
    }

    private static string RenderVarVsExplicit(VariantOptions options, int varSites, int explicitSites)
    {
        CensusReport census = Census([], 100, new CensusVariant("var-vs-explicit", ["IDE0008"], [new("explicit", explicitSites), new("var", varSites)]));

        return CensusProposal.Render(census, _kinds, options, _noHouse, CensusFile, Commit, Engine);
    }

    private static string RenderEmbeddedPredefinedTypes(int frameworkSites, int predefinedSites)
    {
        CensusReport census = Census(
            [],
            100,
            WithZeroRowsForEmbeddedFamilies(new CensusVariant("predefined-types", ["RCS1013"], [new("framework", frameworkSites), new("predefined", predefinedSites)])));

        return RenderEmbedded(census);
    }

    private static string RenderEmbeddedBraces(int alwaysSites, int omittedSites)
    {
        CensusReport census = Census(
            [],
            100,
            WithZeroRowsForEmbeddedFamilies(new CensusVariant(
                "braces",
                ["IDE0011", "RCS1002", "RCS1002FadeOut", "RCS1004", "RCS1004FadeOut"],
                [new("always", alwaysSites), new("omitted", omittedSites)])));

        return RenderEmbedded(census);
    }

    private static CensusVariant[] WithZeroRowsForEmbeddedFamilies(params CensusVariant[] rows)
        => WithZeroRowsFor(RuleKinds.Embedded, rows);

    // A rule-kinds entry with a variant needs a census row for its family; a row of 0 sites writes no line.
    private static CensusVariant[] WithZeroRowsFor(RuleKinds kinds, params CensusVariant[] rows)
    {
        string[] set = [.. rows.Select(static r => r.Family)];
        IEnumerable<CensusVariant> zero = kinds.Entries
            .Where(static e => e.Variant is not null)
            .Select(static e => e.Variant!)
            .Distinct(StringComparer.Ordinal)
            .Where(f => !set.Contains(f, StringComparer.Ordinal))
            .Select(f => new CensusVariant(
                f,
                [.. kinds.Entries.Where(e => e.Variant == f).Select(static e => e.Id)],
                [new("a", 0), new("b", 0)]));
        return [.. rows, .. zero];
    }

    private static CensusReport Census(CensusRule[] rules, int csharpFiles, params CensusVariant[] variants)
        => new(rules, [], csharpFiles, WithZeroRowsFor(_kinds, variants));

    private static CensusReport GoldenInput()
    {
        return new(
            [new("IDE0300", 3, 2), new("IDE0301", 12, 4), new("CA1000", 99, 50), new("CA2007", 40, 10)],
            [new("Older", "net6.0", "9.0"), new("New", "net10.0", "14.0"), new("Old", "net48", "7.3"), new("Mid", "net8.0", "12.0")],
            200,
            [
                new("var-vs-explicit", ["IDE0008"], [new("var", 86), new("explicit", 14)]),
                new("braces", ["IDE0011", "RCS1002", "RCS1004"], [new("always", 55), new("omitted", 45)]),
                new("namespace-style", ["IDE0161"], [new("block-scoped", 0), new("file-scoped", 0)]),
            ]);
    }

    private static string RenderGoldenInput()
        => RenderHand(GoldenInput());
}
