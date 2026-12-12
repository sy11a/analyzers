using Sy11a.Gate;

namespace Sy11a.Git.Rules;

// One rule of the gate: what the report calls it, what it needs to run and
// the check itself.
internal interface IGitRule
{
    // The rule as the report names it: its id, its title and its text.
    RuleInfo Info { get; }

    // The inputs the rule needs; the runner skips it when one is missing.
    RuleInputs Needs { get; }

    // The check of one change: the findings, the advisory signals and the
    // reason GitHub could not be reached while it ran (R-011).
    Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct);
}
