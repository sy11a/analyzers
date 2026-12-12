namespace Sy11a.Gate.Variants;

/// <summary>
/// A head site of a variant family on a changed line whose variant is not the
/// file's variant (case 0006 R-044, judgement). Carries the variant the head
/// chose and the 1-based line span the head occupied. Living in its own file
/// keeps the Roslyn-free <see cref="HabitSpan"/> next to the only struct that
/// uses it across the assembly's public surface.
/// </summary>
public readonly record struct FileHabitDeviation(string Variant, HabitSpan Span);
