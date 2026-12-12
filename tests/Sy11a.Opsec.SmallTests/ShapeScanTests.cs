using System.Globalization;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// The text walk of the two shape rules (case 0013 R-021, R-022): the lines numbered from 1 with a trailing carriage return
/// trimmed, and a pattern that can match nothing - which no shipped shape does, but a hand edit could ship - ends the walk
/// instead of looping on the same position.
/// </summary>
public sealed class ShapeScanTests
{
    private static OpsecShape EmptyMatching { get; } = OpsecRules.Parse(OpsecRulesTests.Doc(
        """{"id":"q-run","rule":"SYO0002","kind":"a run","pattern":"q*","description":"d"}""",
        OpsecRulesTests.Address)).Shapes[0];

    [Theory]
    [InlineData("", "1:")]
    [InlineData("one", "1:one")]
    [InlineData("one\r\ntwo\n", "1:one|2:two|3:")]
    [InlineData("a\r\r\nb\r", "1:a\r|2:b")]
    public void The_lines_are_numbered_from_1_with_one_trailing_carriage_return_trimmed(string text, string expected)
        => Assert.Equal(expected, string.Join('|', ShapeScan.Lines(text).Select(static line => line.Number.ToString(CultureInfo.InvariantCulture) + ":" + line.Text)));

    [Theory]
    [InlineData("abc", "")]
    [InlineData("aqqb", "1:2")]
    [InlineData("qq qqq", "0:2 3:3")]
    public void A_pattern_that_can_match_nothing_still_ends_the_candidate_walk(string line, string expected)
        => Assert.Equal(expected, string.Join(' ', ShapeScan.Candidates(line, [EmptyMatching]).Select(static hit => string.Create(CultureInfo.InvariantCulture, $"{hit.Index}:{hit.Length}"))));

    [Theory]
    [InlineData("abc", "")]
    // Inside a word the run is rejected and the walk goes on; standing alone it is a hit.
    [InlineData("aqqb", "")]
    [InlineData("qq qqq", "1 4")]
    public void A_pattern_that_can_match_nothing_still_ends_the_secret_walk(string line, string expected)
        => Assert.Equal(expected, string.Join(' ', ShapeScan.SecretHits(line, [EmptyMatching]).Select(static hit => hit.Column.ToString(CultureInfo.InvariantCulture))));

    // A body whose last class is followed by an escaped bracket and holds one itself: the end bound reads the last
    // UNESCAPED class ("[a-z\[]"), skipping the escaped "\]" behind it and the escaped "\[" inside it.
    private static OpsecShape EscapedBrackets { get; } = OpsecRules.Parse(OpsecRulesTests.Doc(
        """{"id":"zq-escaped","rule":"SYO0002","kind":"a bracketed run","pattern":"zq_[a-z\\[]{4}(?:\\])?","description":"d"}""",
        OpsecRulesTests.Address)).Shapes[0];

    [Theory]
    // A lowercase letter behind the body is the body's own class run on: no hit.
    [InlineData("zq_abcde", "")]
    // An uppercase letter, a digit or an underscore is a token character but outside the body's class: a new word, a hit.
    [InlineData("zq_abcdE", "1")]
    [InlineData("x zq_abcd7", "3")]
    [InlineData("zq_abcd_old", "1")]
    // The optional escaped bracket closes the match on a non-word character: nothing behind it fuses.
    [InlineData("zq_abcd]e", "1")]
    public void The_end_bound_is_the_last_unescaped_character_class_of_the_pattern(string line, string expected)
        => Assert.Equal(expected, string.Join(' ', ShapeScan.SecretHits(line, [EscapedBrackets]).Select(static hit => hit.Column.ToString(CultureInfo.InvariantCulture))));

    // A literal closing bracket with no class before it: no character class, so the end bound keeps the whole token run (a
    // word character or a hyphen fuses), the way the PEM header's classless pattern does.
    private static OpsecShape LiteralBracket { get; } = OpsecRules.Parse(OpsecRulesTests.Doc(
        """{"id":"zq-literal","rule":"SYO0002","kind":"a literal bracket","pattern":"zq_ab]cd","description":"d"}""",
        OpsecRulesTests.Address)).Shapes[0];

    [Theory]
    [InlineData("zq_ab]cd", "1")]
    [InlineData("zq_ab]cd.", "1")]
    [InlineData("zq_ab]cdE", "")]
    [InlineData("zq_ab]cd-", "")]
    public void A_pattern_whose_bracket_opens_no_class_keeps_the_whole_token_run_as_its_end_bound(string line, string expected)
        => Assert.Equal(expected, string.Join(' ', ShapeScan.SecretHits(line, [LiteralBracket]).Select(static hit => hit.Column.ToString(CultureInfo.InvariantCulture))));
}
