using Sy11a.Docs.Repository;
using Sy11a.Gate;

namespace Sy11a.Docs.Rules;

// The check of the two session start sets: the findings of the sets that
// are over the budget of their harness, the findings of the cut-offs of
// the harnesses (SYD0004) and the findings or the advisory signals of the
// drift between the two sets.
//
// The run reads this one entry point and no other.
internal static class SessionSetChecks
{
    // The check of the two start sets: the sets are built once, and the
    // findings of the sets and the signals of the drift come of them.
    //
    // The budgets are the settings `sessionBudgetBytes.claude` and
    // `sessionBudgetBytes.opencode` (R-011), and the drift blocks when
    // the setting `loadSetParity` says so (R-083).
    //
    // The snapshot and the inventory are checked here, and the rules
    // below read them without a check of their own.
    public static async Task<SessionSetResult> CheckAsync(
        RepositorySnapshot snapshot,
        ImportClosures closures,
        IReadOnlyDictionary<string, AiCollection> inventory,
        InstructionsResult instructions,
        SessionSetLimits limits,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(limits);

        StartSets sets = await StartSetRule
            .BuildAsync(snapshot, closures, inventory, instructions, ct)
            .ConfigureAwait(false);

        List<Finding> findings = [.. StartSetRule.Check(sets, limits.ClaudeBudget, limits.OpencodeBudget)];
        List<AdvisorySignal> advisory = [];

        // The hard cut-offs of the harnesses (SYD0004): the chain of the
        // `AGENTS.md` files of Codex and the on-demand files of Claude
        // Code.
        findings.AddRange(await CutOffRule
            .CheckAsync(snapshot, inventory, sets, ct)
            .ConfigureAwait(false));

        // The drift between the two start sets (R-083): the findings of it
        // when the repository blocks the drift, and the advisory signals
        // of it when it does not.
        SessionSetResult drift = await LoadSetDriftRule
            .CheckAsync(snapshot, sets, limits.BlockDrift, ct)
            .ConfigureAwait(false);

        findings.AddRange(drift.Findings);
        advisory.AddRange(drift.Advisory);

        return new SessionSetResult(findings, advisory);
    }
}
