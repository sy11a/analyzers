namespace Sy11a.Gate.Tests;

/// <summary>
/// The profile guard (0006 R-042): every refused line names its line number; a consistency rule may take any severity, a
/// quality rule only the policy's own.
/// </summary>
public sealed class ProfileGuardTests
{
    private const string Reason = "# house: why this line exists";

    // CA1001 is raised only by the policy's bulk key; CA2100 has an explicit line; CA9000 is a quality rule the policy
    // names nowhere (no explicit line, and the lookup below has no bulk value for it).
    private static readonly RuleKinds _kinds = RuleKinds.Parse(
        "["
        + """{"id":"CA1001","kind":"quality","effect":"warn","variant":null,"reason":"r"},"""
        + """{"id":"CA2100","kind":"quality","effect":"block","variant":null,"reason":"r"},"""
        + """{"id":"CA9000","kind":"quality","effect":"warn","variant":null,"reason":"r"},"""
        + """{"id":"IDE0008","kind":"consistency","effect":"warn","variant":"var-vs-explicit","reason":"r"},"""
        + """{"id":"IDE0011","kind":"consistency","effect":"warn","variant":null,"reason":"r"}"""
        + "]");

    private static readonly ProfileOptions _options = ProfileOptions.Parse(
        """[{"key":"csharp_style_var_elsewhere","family":"var-vs-explicit","values":["true","false"],"reason":"r"}]""");

    private static readonly Dictionary<string, string> _explicitPolicy = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CA2100"] = "error",
        ["IDE0008"] = "error",
    };

    public static TheoryData<string, int, string> Refusals()
    {
        return new()
        {
            { Lines(Reason, "[*.cs]"), 2, "section headers are not allowed" },
            { Lines("csharp_style_var_elsewhere"), 1, "not a key = value line" },
            { Lines(" = true"), 1, "key and value must both be non-empty" },
            { Lines("csharp_style_var_elsewhere ="), 1, "key and value must both be non-empty" },
            { Lines("csharp_style_var_elsewhere = true # why"), 1, "inline comments are not allowed" },
            { Lines("csharp_style_var_elsewhere = true ; why"), 1, "inline comments are not allowed" },
            { Lines("is_global = true"), 1, "'is_global' is set by the gate" },
            { Lines("IS_GLOBAL = true"), 1, "'IS_GLOBAL' is set by the gate" },
            { Lines("global_level = 999"), 1, "'global_level' is set by the gate" },
            { Lines("csharp_style_var_elsewhere = true", "CSHARP_STYLE_VAR_ELSEWHERE = true"), 2, "duplicate key 'CSHARP_STYLE_VAR_ELSEWHERE' (first on line 1)" },
            { Lines(Reason, "dotnet_diagnostic.IDE0008.severity = none", Reason, "dotnet_diagnostic.ide0008.severity = none"), 4, "duplicate key" },
            { Lines(Reason, "dotnet_analyzer_diagnostic.severity = none"), 2, "bulk and category severity keys are not allowed" },
            { Lines(Reason, "dotnet_analyzer_diagnostic.category-Style.severity = none"), 2, "bulk and category severity keys are not allowed" },
            { Lines("dotnet_diagnostic.IDE0008.severity = none"), 1, "has no # reason directly above it" },
            { Lines(Reason, string.Empty, "dotnet_diagnostic.IDE0008.severity = none"), 3, "has no # reason directly above it" },
            { Lines("#", "dotnet_diagnostic.IDE0008.severity = none"), 2, "has no # reason directly above it" },
            { Lines(Reason, "csharp_style_var_elsewhere = true", "dotnet_diagnostic.IDE0008.severity = none"), 3, "has no # reason directly above it" },
            { Lines(Reason, "dotnet_diagnostic.IDE0008.severity = off"), 2, "severity value 'off' for 'IDE0008' is not one of" },
            { Lines(Reason, "dotnet_diagnostic.IDE0008.severity = none:error"), 2, "is not one of" },
            { Lines(Reason, "dotnet_diagnostic.CA9999.severity = none"), 2, "'CA9999' has no line in the kinds file" },
            { Lines(Reason, "dotnet_diagnostic.ca2100.severity = error"), 2, "write the rule id as CA2100" },
            { Lines(Reason, "dotnet_diagnostic.Ide0008.severity = none"), 2, "write the rule id as IDE0008" },
            { Lines(Reason, "dotnet_diagnostic.CA2100.severity = warning"), 2, "'CA2100' is a quality rule: a profile cannot change its severity from error to warning" },
            { Lines(Reason, "dotnet_diagnostic.CA2100.severity = none"), 2, "cannot change its severity from error to none" },
            { Lines(Reason, "dotnet_diagnostic.CA9000.severity = error"), 2, "'CA9000': the policy severity is unknown" },
            { Lines("dotnet_style_qualification_for_field = true"), 1, "option 'dotnet_style_qualification_for_field' is not on the profile option list" },
            { Lines("dotnet_code_quality.CA1062.null_check_validation_methods = M"), 1, "is not on the profile option list" },
            { Lines("dotnet_diagnostic.CA2100.x.severity = none"), 1, "is not on the profile option list" },
            { Lines("csharp_style_var_elsewhere = maybe"), 1, "option 'csharp_style_var_elsewhere' cannot be 'maybe' (allowed: true, false)" },
            { Lines("csharp_style_var_elsewhere = true:warning"), 1, "cannot be 'true:warning'" },
            { Lines("csharp_style_var_elsewhere = TRUE"), 1, "cannot be 'TRUE'" },
            { Lines("CSHARP_STYLE_VAR_ELSEWHERE = true"), 1, "write the option key as csharp_style_var_elsewhere" },
            { Lines("Csharp_Style_Var_Elsewhere = true"), 1, "write the option key as csharp_style_var_elsewhere" },
        };
    }

    // #515 item 5: the parsed (reason, key, value) triples, trimmed, in file order; nothing else of the text.
    [Fact]
    public void Lines_GivesTheReasonKeyAndValueOfEveryKeyLine_AndNothingElse()
    {
        const string text = "\uFEFF# free\n\n  ;  why  \r\n  dotnet_diagnostic.IDE0008.severity  =  none \n# not a reason for the next line\n\ncsharp_style_var_elsewhere=true\n# trailing\n";

        IReadOnlyList<ProfileGuardLine> lines = ProfileGuard.Lines(text);

        Assert.Equal(
            [new ProfileGuardLine("why", "dotnet_diagnostic.IDE0008.severity", "none"), new ProfileGuardLine(Reason: null, "csharp_style_var_elsewhere", "true")],
            lines);
    }

    [Fact]
    public void Lines_ACommentOnlyText_HasNoLines() => Assert.Empty(ProfileGuard.Lines("# a\n\n; b\n"));

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Check_ARefusedLine_IsNamedByItsLineNumber(string text, int line, string detail)
    {
        ProfileGuardRefusal refusal = Assert.Single(Check(text));

        Assert.Equal(line, refusal.Line);
        Assert.Contains(detail, refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("error")]
    [InlineData("warning")]
    [InlineData("suggestion")]
    [InlineData("silent")]
    [InlineData("none")]
    [InlineData("None")]
    public void Check_AConsistencyRule_IsAcceptedAtAnySeverity(string severity) =>
        Assert.Empty(Check(Lines(Reason, "dotnet_diagnostic.IDE0008.severity = " + severity, "; another reason", "dotnet_diagnostic.IDE0011.severity = " + severity)));

    [Theory]
    [InlineData("error")]
    [InlineData("ERROR")]
    public void Check_AQualityRuleAtThePolicysSeverity_IsAccepted(string severity) =>
        Assert.Empty(Check(Lines(Reason, "dotnet_diagnostic.CA2100.severity = " + severity)));

    [Theory]
    [InlineData("warning")]
    [InlineData("none")]
    public void Check_TheEmbeddedIde0007VariantTwin_IsAcceptedWithAReason(string severity) =>
        Assert.Empty(ProfileGuard.Check(Lines(Reason, "dotnet_diagnostic.IDE0007.severity = " + severity), RuleKinds.Embedded, _options, id => ExplicitElseBulk(id)));

    [Fact]
    public void Check_AValidOptionWithCommentsBlankLinesAndTabs_IsAccepted()
    {
        string text = Lines(
            "# a profile",
            string.Empty,
            "   ",
            "; a semicolon comment",
            "csharp_style_var_elsewhere\t=\tfalse",
            "  " + Reason,
            "  DOTNET_DIAGNOSTIC.IDE0008.SEVERITY = warning",
            string.Empty);

        Assert.Empty(Check(text));
    }

    [Fact]
    public void Check_AnEmptyText_IsAccepted() => Assert.Empty(Check(string.Empty));

    [Fact]
    public void Check_EveryBadLine_IsReportedInLineOrder()
    {
        IReadOnlyList<ProfileGuardRefusal> refusals = Check(Lines("is_global = true", "csharp_style_var_elsewhere = true", "[*]", "x = y"));

        Assert.Equal([1, 3, 4], refusals.Select(r => r.Line));
    }

    [Theory]
    [InlineData('\r', "U+000D")]
    [InlineData('\u0085', "U+0085")]
    [InlineData('\u2028', "U+2028")]
    [InlineData('\u2029', "U+2029")]
    [InlineData('\0', "U+0000")]
    [InlineData('\u0001', "U+0001")]
    [InlineData('\u001F', "U+001F")]
    [InlineData('\u007F', "U+007F")]
    [InlineData('\u0080', "U+0080")]
    [InlineData('\u0090', "U+0090")]
    [InlineData('\u009F', "U+009F")]
    [InlineData('\uFEFF', "U+FEFF")]
    [InlineData('\u200B', "U+200B")]
    public void Check_ARoslynLineBreakOrAControlCharacter_IsRefusedOnItsLine(char offender, string codePoint)
    {
        string text = Lines("csharp_style_var_elsewhere = true", Reason, "# hidden" + offender + "dotnet_diagnostic.CA2100.severity = none", "# tail");

        ProfileGuardRefusal refusal = Assert.Single(Check(text));

        Assert.Equal(3, refusal.Line);
        Assert.Contains(codePoint, refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_ALoneCarriageReturnOnTheFirstLine_IsRefusedOnLineOne() =>
        Assert.Equal(1, Assert.Single(Check("# a\rdotnet_diagnostic.CA2100.severity = none\n")).Line);

    [Fact]
    public void Check_WindowsLineEnds_AreAccepted() =>
        Assert.Empty(Check(Reason + "\r\ndotnet_diagnostic.IDE0008.severity = none\r\ncsharp_style_var_elsewhere = true\r\n"));

    [Fact]
    public void Check_WindowsLineEnds_KeepTheLineNumbers() =>
        Assert.Equal(2, Assert.Single(Check(Reason + "\r\nis_global = true\r\n")).Line);

    [Fact]
    public void Check_ALeadingByteOrderMark_IsAccepted() =>
        Assert.Empty(Check("\uFEFF" + Reason + "\ndotnet_diagnostic.IDE0008.severity = none\n"));

    [Fact]
    public void Check_ALeadingByteOrderMark_DoesNotHideTheFirstLine() =>
        Assert.Equal(1, Assert.Single(Check("\uFEFFis_global = true\n")).Line);

    // Only one leading byte order mark is stripped; a second one right behind it is a stray U+FEFF on line one.
    [Fact]
    public void Check_ASecondLeadingByteOrderMark_IsRefusedOnLineOne()
    {
        ProfileGuardRefusal refusal = Assert.Single(Check("\uFEFF\uFEFF" + Reason + "\ndotnet_diagnostic.IDE0008.severity = none\n"));

        Assert.Equal(1, refusal.Line);
        Assert.Contains("U+FEFF", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_AStrayByteOrderMarkAtTheStartOfALaterLine_IsRefusedOnThatLine()
    {
        ProfileGuardRefusal refusal = Assert.Single(Check(Lines("csharp_style_var_elsewhere = true", "\uFEFF" + Reason, "dotnet_diagnostic.IDE0008.severity = none")));

        Assert.Equal(2, refusal.Line);
        Assert.Contains("U+FEFF", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("\uFEFF", "")]
    [InlineData("\uFEFFa = b\n", "a = b\n")]
    [InlineData("\uFEFF\uFEFFa", "\uFEFFa")]
    [InlineData("a\uFEFF", "a\uFEFF")]
    [InlineData("a = b\n", "a = b\n")]
    public void StripBom_RemovesOnlyOneLeadingByteOrderMark(string text, string expected) =>
        Assert.Equal(expected, ProfileGuard.StripBom(text));

    [Fact]
    public void StripBom_Null_Throws() => _ = Assert.Throws<ArgumentNullException>(() => ProfileGuard.StripBom(null!));

    [Fact]
    public void Check_AQualityRuleRaisedOnlyByTheBulkKey_IsAcceptedAtTheBulkSeverityAndRefusedBelowIt()
    {
        Assert.Empty(Check(Lines(Reason, "dotnet_diagnostic.CA1001.severity = error")));

        ProfileGuardRefusal refusal = Assert.Single(Check(Lines(Reason, "dotnet_diagnostic.CA1001.severity = none")));
        Assert.Equal(2, refusal.Line);
        Assert.Contains("cannot change its severity from error to none", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_NullArguments_Throw()
    {
        _ = Assert.Throws<ArgumentNullException>(() => ProfileGuard.Check(null!, _kinds, _options, id => ExplicitElseBulk(id)));
        _ = Assert.Throws<ArgumentNullException>(() => ProfileGuard.Check(string.Empty, null!, _options, id => ExplicitElseBulk(id)));
        _ = Assert.Throws<ArgumentNullException>(() => ProfileGuard.Check(string.Empty, _kinds, null!, id => ExplicitElseBulk(id)));
        _ = Assert.Throws<ArgumentNullException>(() => ProfileGuard.Check(string.Empty, _kinds, _options, null!));
    }

    [Fact]
    public void Severities_OfCheckedText_MapsEveryIdToItsLowerCaseSeverity()
    {
        const string text = "\uFEFF" + Reason + "\r\ndotnet_diagnostic.IDE0008.severity = Error\r\n" + Reason + "\r\ndotnet_diagnostic.CA2100.severity = error\r\n"
            + "csharp_style_var_elsewhere = true\r\n" + Reason + "\r\ndotnet_diagnostic.IDE0011.severity = none\r\n";
        Assert.Empty(Check(text));

        IReadOnlyDictionary<string, string> severities = ProfileGuard.Severities(text);

        Assert.Equal(3, severities.Count);
        Assert.Equal("error", severities["IDE0008"]);
        Assert.Equal("error", severities["CA2100"]);
        Assert.Equal("none", severities["ide0011"]);
        Assert.False(severities.ContainsKey("csharp_style_var_elsewhere"));
    }

    [Fact]
    public void Severities_OfATextWithoutSeverityLines_IsEmpty() =>
        Assert.Empty(ProfileGuard.Severities(Lines("# only a comment", "csharp_style_var_elsewhere = true")));

    // The guard's re-check lookup, built the way ProfilePackage builds it from the policy globalconfig: the explicit line,
    // else the bulk value; CA9000 stands for an id whose policy severity is unknown.
    private static string? ExplicitElseBulk(string id)
    {
        if (_explicitPolicy.TryGetValue(id, out string? severity))
        {
            return severity;
        }

        return id is "CA9000" ? null : "error";
    }

    private static IReadOnlyList<ProfileGuardRefusal> Check(string text) => ProfileGuard.Check(text, _kinds, _options, id => ExplicitElseBulk(id));

    private static string Lines(params string[] lines) => string.Join('\n', lines);
}
