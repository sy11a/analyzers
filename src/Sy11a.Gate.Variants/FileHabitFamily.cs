namespace Sy11a.Gate.Variants;

/// <summary>
/// One variant family's row in the per-file habit (case 0006 R-044): the
/// kebab-case family id, the rule ids the family stands for, the first
/// rule id (used as the reporting id), the variant the file holds at the
/// base ref, that variant's share of the family's base sites, the head
/// sites on a changed line whose analyzer finding only repeats the habit
/// and may be dropped (1-based, Roslyn-free), and the head sites on a
/// changed line whose variant is not the file's variant. Both site lists
/// keep source order.
/// </summary>
public sealed record FileHabitFamily(
    string Family,
    IReadOnlyList<string> RuleIds,
    string FirstRuleId,
    string Variant,
    double Share,
    IReadOnlyList<HabitSpan> DroppableSites,
    IReadOnlyList<FileHabitDeviation> Deviations);
