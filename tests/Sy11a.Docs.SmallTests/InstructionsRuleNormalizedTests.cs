using System.Reflection;
using Sy11a.Docs.Rules;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The normalised pattern of an <c>instructions</c> entry of <c>opencode.json</c> (case 0009 R-051, #861): the pattern with its
/// '..' segments resolved, and null when the pattern names a file outside the repository.
/// <para>
/// The normalisation is private to <c>InstructionsRule</c>, so the rows reach it by reflection — the road the small tests of the
/// other projects take for a helper that is private to its rule (#971). The rule reads the same answer for the braces of an entry:
/// every alternative of a group is normalised on its own, and one alternative that leaves the repository makes the entry outside
/// as a whole (#861).
/// </para>
/// </summary>
public sealed class InstructionsRuleNormalizedTests
{
    private const BindingFlags NonPublicStatic = BindingFlags.NonPublic | BindingFlags.Static;

    // The normalisation of the rule: the answer of a pattern, and null when the pattern leaves the repository.
    private static readonly MethodInfo _normalized = typeof(InstructionsRule).GetMethod("Normalized", NonPublicStatic)!;

    // An empty segment and a '.' name no directory: the segments of the pattern are joined again without them.
    [Theory]
    [InlineData("a/./b.md", "a/b.md")]
    [InlineData("./AGENTS.md", "AGENTS.md")]
    [InlineData("a//b.md", "a/b.md")]
    public void Normalized_DropsTheEmptySegmentAndTheDot(string pattern, string expected)
        => Assert.Equal(expected, Normalized(pattern));

    // A '..' removes the segment before it when that segment is a real name: a glob segment ('*', '*.md') names a child of a
    // directory and is a real name too. A '.' names no directory either, so the '..' behind it still finds the real name before it.
    [Theory]
    [InlineData("docs/../x.md", "x.md")]
    [InlineData("*/../x.md", "x.md")]
    [InlineData("a/./../x.md", "x.md")]
    public void Normalized_RemovesTheRealNameBeforeADotDot(string pattern, string expected)
        => Assert.Equal(expected, Normalized(pattern));

    // A '..' that no real name stands before — nothing at all, or '**' segments only, which may stand for no segment — may stand
    // at the root of the repository, and it then names the parent of the root: the pattern is null.
    [Theory]
    [InlineData("../x.md", null)]
    [InlineData("./../x.md", null)]
    [InlineData("a/../../x.md", null)]
    [InlineData("**/../x.md", null)]
    public void Normalized_IsNullWhenThePatternLeavesTheRepository(string pattern, string? expected)
        => Assert.Equal(expected, Normalized(pattern));

    // A '..' behind a '**' or behind another '..' stands as it is, for the glob of opencode collapses no '..' there (#861): the
    // real name before the '**' keeps the '..' inside the repository, and the second '..' stands behind the first one.
    [Theory]
    [InlineData("a/**/../x.md", "a/**/../x.md")]
    [InlineData("a/**/../../x.md", "a/**/../../x.md")]
    public void Normalized_KeepsADotDotBehindAGlobOrAnotherDotDot(string pattern, string expected)
        => Assert.Equal(expected, Normalized(pattern));

    // A trailing separator and a trailing '.' are no file of the repository: opencode reads nothing for 'AGENTS.md/' and for
    // 'AGENTS.md/.', and the matcher matches the whole path, so the result ends with a '/' and matches no file.
    [Theory]
    [InlineData("AGENTS.md/", "AGENTS.md/")]
    [InlineData("AGENTS.md/.", "AGENTS.md/")]
    public void Normalized_KeepsTheTrailingSeparatorAndTheTrailingDot(string pattern, string expected)
        => Assert.Equal(expected, Normalized(pattern));

    // A pattern that names no segment at all is the empty pattern: the matcher of the loader matches it against nothing.
    [Theory]
    [InlineData(".", "")]
    public void Normalized_IsEmptyForAPatternThatNamesNoSegment(string pattern, string expected)
        => Assert.Equal(expected, Normalized(pattern));

    // A pattern that changes nothing is the pattern itself: the segments are joined again with a '/' between them.
    [Theory]
    [InlineData("docs/a.md", "docs/a.md")]
    public void Normalized_KeepsAPatternThatChangesNothing(string pattern, string expected)
        => Assert.Equal(expected, Normalized(pattern));

    // The normalised pattern of a pattern: the answer of the rule.
    private static string? Normalized(string pattern)
        => (string?)_normalized.Invoke(null, [pattern]);
}
