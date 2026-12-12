using System.Text.RegularExpressions;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The `phase: &lt;name&gt; &lt;seconds&gt;s` lines a tool writes to stderr with SY11A_PHASE_TIMINGS=1 (#1368 C8), for the child
/// process rows of sy11a-lint, sy11a-test and sy11a-arch.
/// </summary>
public static partial class PhaseLines
{
    /// <summary>
    /// The stderr of the run with the switch on names every phase of <paramref name="expected"/> in a well-formed line, and the
    /// stderr of the run with the switch off has no phase line.
    /// </summary>
    public static void AssertOnlyWithTheSwitch(string switchedOnError, string switchedOffError, IReadOnlyCollection<string> expected)
    {
        string[] names = [.. Line.Matches(switchedOnError).Select(m => m.Groups["name"].Value)];
        Assert.NotEmpty(expected);
        Assert.All(expected, phase => Assert.Contains(phase, names, StringComparer.Ordinal));
        Assert.DoesNotContain("phase:", switchedOffError, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"^phase: (?<name>[a-z]+) [0-9]+\.[0-9]{2}s\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Line { get; }
}
