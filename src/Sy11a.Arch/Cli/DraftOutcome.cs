using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Arch.Cli;

// `sy11a-arch init` draft (case 0004 Shape 4): one layer per source
// namespace, one rule per layer that has uses with S != T, one metric
// entry per (project, symbol) over its threshold, all sorted and
// collision-free. Cycles end the draft as their own outcome (cycles are
// not debt, operator 2026-10-12), so callers get a union: a Draft or a
// list of cycle strings.
internal abstract record DraftOutcome
{
    internal sealed record Ok(InitDraft Draft, IReadOnlyList<Use> Uses) : DraftOutcome;

    internal sealed record CycleFailure(IReadOnlyList<string> Messages) : DraftOutcome;
}
