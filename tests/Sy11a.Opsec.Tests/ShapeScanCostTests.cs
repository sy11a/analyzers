using Sy11a.Gate;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.Tests;

/// <summary>
/// The cost of the shape walk on a hostile line (case 0013 R-021): a line of a megabyte whose every candidate is rejected for
/// its leading word bound must still scan in linear time - a tracked file is attacker-shaped content, and a scan that turns
/// quadratic on it stalls every pre-commit hook of the repository. Large tier: the row runs a megabyte through the rules.
/// </summary>
public sealed class ShapeScanCostTests
{
    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(5);

    [Theory]
    // FAILING UNTIL FIXED (known, from the security review): ShapeScan.BoundedMatches restarts a match rejected for its
    // leading bound at match.Index + 1, and each restart matches to the end of the run again - quadratic in the line length.
    [InlineData("xsk-")]
    [InlineData("7sk-")]
    [InlineData("_sk-")]
    public async Task A_megabyte_line_of_rejected_candidates_scans_within_the_boundAsync(string unit)
    {
        SecretShapeRule rule = new(OpsecRules.Embedded.Of(OpsecRules.SecretRuleId));
        ScannedFile file = new("a.txt", "a.txt", string.Concat(Enumerable.Repeat(unit, (1 << 20) / unit.Length)), Bytes: null);
        List<Finding> findings = [];

        // The check runs on the pool so the bound can end the row; a walk that overruns it fails the row with a TimeoutException.
        await Task.Run(() => rule.Check(file, findings), TestContext.Current.CancellationToken)
            .WaitAsync(_bound, TimeProvider.System, TestContext.Current.CancellationToken);

        Assert.Empty(findings);
    }
}
