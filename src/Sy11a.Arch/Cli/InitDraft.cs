namespace Sy11a.Arch.Cli;

// The drafter's draft. `CycleMessages` is the list of cycles the drafter
// detected (formatted as "A → B → A"). Empty in normal mode (the drafter
// returns CycleFailure instead). In profile mode (case 0006 R-050a) it is
// the cycles the drafter has recorded as `debt: true` rules with the reason
// `namespace cycle (init)`: InitCommand writes them to stderr before the
// draft and InitSelfCheck lets the recorded cycle be invisible to the
// DependencyAnalyzer's profile-mode cycle rule. The parameter defaults to
// null so the existing three-argument call sites (the YAML writer tests)
// keep their positional shape, like `RuleSpec`'s `Debt` / `Reason`.
internal sealed record InitDraft(
    IReadOnlyList<LayerSpec> Layers,
    IReadOnlyList<RuleSpec> Rules,
    IReadOnlyList<MetricDebtDraftEntry> MetricDebt,
    IReadOnlyList<string>? CycleMessages = null);
