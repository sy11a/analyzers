using System.Collections.Frozen;

namespace Sy11a.Gate.Workspace;

// The set of rule IDs `sy11a-arch check` reports in profile mode and owns
// (case 0006 R-052, R-054, R-060). The set must be exactly the IDs sy11a-arch
// itself reports in profile mode: if it ever contains an ID arch does not
// report, a lint-side filter or verdict split would let that ID slip through
// lint ownership and fail open. The corresponding test in
// `Sy11a.Arch.Tests` pins this list against arch's `RuleInfoTable`, so a new
// arch rule must be added here at the same time it lands in arch. Lint owns
// every other ID, so its verdict pass hands the verdict list to
// `VerdictCheck.CheckAll` with
// `owns: id => !ProfileRuleOwnership.IsArchOwned(id)`. Track D's step 2
// inject iterates the same list to write one
// `dotnet_diagnostic.<id>.severity = none` line per entry in the profile
// globalconfig, so whichever lands second uses this definition.
public static class ProfileRuleOwnership
{
    public static IReadOnlyList<string> ArchOwnedIds { get; } =
    [
        "SYA0001",
        "SYA0002",
        "SYA0005",
        "SYA0101",
        "SYA0102",
        "SYA0103",
        "SYA0104",
        "SYA0107",
        "SYA1001",
        "SYA1002",
        "SYA1003",
        "SYA1004",
        "SYA1101",
        "SYA1102",
        "SYA1103",
        "SYA1201",
    ];

    private static readonly FrozenSet<string> _archOwnedIds = ArchOwnedIds.ToFrozenSet(StringComparer.Ordinal);

    public static bool IsArchOwned(string ruleId)
    {
        ArgumentNullException.ThrowIfNull(ruleId);

        return _archOwnedIds.Contains(ruleId);
    }
}