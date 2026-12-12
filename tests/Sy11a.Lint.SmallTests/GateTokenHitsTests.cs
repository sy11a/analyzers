using System.Text.RegularExpressions;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The gate-token scan of SY-BUILDPROP: the candidate regex has no lookbehind, so the left boundary is checked in code.
/// The reference is the original lookbehind pattern, run with backtracking.
/// </summary>
public sealed partial class GateTokenHitsTests
{
    [GeneratedRegex("(?<![A-Za-z0-9_])(?:_?Sy11aLint[A-Za-z0-9_]*|sy11a-lint)", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex OldPattern { get; }

    private static string[] Old(string value) => [.. OldPattern.Matches(value).Select(m => m.Value)];

    public static TheoryData<string> NotHits()
    {
        return
        [
            "x_sy11alint",
            "x_Sy11aLint",
            "xSy11aLintFoo",
            "9sy11a-lint",
            "foo",
        ];
    }

    [Theory]
    [MemberData(nameof(NotHits))]
    public void InsideAnotherIdentifier_IsNotAHit(string value) =>
        Assert.Empty(BuildFileXmlScanner.GateTokenHits(value));

    [Theory]
    [InlineData("Sy11aLint")]
    [InlineData("<Sy11aLint")]
    [InlineData("\"Sy11aLint\"")]
    [InlineData("$(Sy11aLint)")]
    [InlineData("a.Sy11aLint")]
    public void AtABoundary_IsAHit(string value) =>
        Assert.Equal<string>(["Sy11aLint"], BuildFileXmlScanner.GateTokenHits(value), StringComparer.Ordinal);

    [Fact]
    public void TheUnderscoreIsPartOfTheTokenAtTheStart_SoALowercaseUnderscoreFormIsAHit() =>
        Assert.Equal<string>(["_sy11alint"], BuildFileXmlScanner.GateTokenHits("_sy11alint"), StringComparer.Ordinal);

    [Fact]
    public void TheLiteralAndTheUnderscoreForm_AreHitsWithTheirOwnSpelling()
    {
        Assert.Equal<string>(["sy11a-lint"], BuildFileXmlScanner.GateTokenHits("run sy11a-lint now"), StringComparer.Ordinal);
        Assert.Equal<string>(["_Sy11aLintRunDir"], BuildFileXmlScanner.GateTokenHits("$(_Sy11aLintRunDir)"), StringComparer.Ordinal);
    }

    public static TheoryData<string> EquivalenceInputs()
    {
        return
        [
            string.Empty,
            "no candidate here",
            "Sy11aLint",
            "Sy11aLint sy11a-lint _Sy11aLintFoo",
            "aSy11aLint Sy11aLintX",
            "__Sy11aLint",
            "_sy11alint",
            "Sy11aLintSy11aLint",
            "sy11a-lintSy11aLint",
            "_Sy11aLint_sy11a-lint",
            "SY11ALINTfoo",
            "SY11A-LINT",
            "xsy11a-lint sy11a-lint",
            "$(Sy11aLint).$(_Sy11aLint)",
            "αSy11aLint ésy11a-lint",
            "-sy11a-lint-",
            "Sy11aLin Sy11aLint",
        ];
    }

    [Theory]
    [MemberData(nameof(EquivalenceInputs))]
    public void HitsEqualTheOriginalPatternsMatches_InTheSameOrder(string value) =>
        Assert.Equal<string>(Old(value), BuildFileXmlScanner.GateTokenHits(value), StringComparer.Ordinal);

    [Fact]
    public void AHundredThousandCharactersWithoutAHit_CompletesAndYieldsNothing()
    {
        string value = string.Concat(Enumerable.Repeat("xSy11aLint", 10_000));

        Assert.Equal(100_000, value.Length);
        Assert.Empty(BuildFileXmlScanner.GateTokenHits(value));
    }

    [Fact]
    public void AHundredThousandCharactersOfHits_YieldsEveryHit()
    {
        string value = string.Concat(Enumerable.Repeat(" Sy11aLint", 10_000));

        string[] hits = [.. BuildFileXmlScanner.GateTokenHits(value)];

        Assert.Equal(10_000, hits.Length);
        Assert.All(hits, h => Assert.Equal("Sy11aLint", h));
    }
}
