using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.SmallTests;

// #575 item 2: the habit warning order is total, so two warnings on the same start position have a fixed order whatever
// order they arrive in.
public sealed class ProfileHabitWarningComparerTests
{
    [Fact]
    public void WarningsOnTheSameStart_AreOrderedByEnd_ThenRuleId_ThenMessage_WhateverTheInputOrder()
    {
        ProfileFinding[] expected =
        [
            Warning("IDE0007", "a", 3, 5, 3, 8),
            Warning("IDE0007", "b", 3, 5, 3, 8),
            Warning("IDE0008", "a", 3, 5, 3, 8),
            Warning("IDE0007", "a", 3, 5, 3, 9),
            Warning("IDE0007", "a", 3, 5, 4, 1),
        ];

        List<ProfileFinding> forward = [.. expected];
        forward.Sort(ProfileHabitStep.WarningComparer.Instance);
        List<ProfileFinding> backward = [.. expected.Reverse()];
        backward.Sort(ProfileHabitStep.WarningComparer.Instance);

        Assert.Equal(expected, forward);
        Assert.Equal(expected, backward);
    }

    [Fact]
    public void TwoEqualWarnings_CompareAsEqual()
    {
        ProfileFinding first = Warning("IDE0007", "a", 3, 5, 3, 8);
        ProfileFinding second = Warning("IDE0007", "a", 3, 5, 3, 8);

        Assert.Equal(0, ProfileHabitStep.WarningComparer.Instance.Compare(first, second));
    }

    private static ProfileFinding Warning(string ruleId, string message, int startLine, int startColumn, int endLine, int endColumn)
        => new(ruleId, "warning", message, "App/x.cs", startLine, startColumn, endLine, endColumn, Kind: "consistency", Effect: "warn");
}
