using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The failure a refused or failed load answers, asserted to carry the given rule id. Linked into Sy11a.Arch.Tests.Profile, so
/// the parent's and the child's rows check a failure one way.
/// </summary>
internal static class LoadFailures
{
    public static LoadOutcome.Failed Under(string ruleId, LoadOutcome.Failed? failure)
    {
        LoadOutcome.Failed failed = Assert.IsType<LoadOutcome.Failed>(failure);
        Assert.Equal(ruleId, failed.RuleId);
        return failed;
    }
}
