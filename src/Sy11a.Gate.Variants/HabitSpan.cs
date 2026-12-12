using System.Runtime.InteropServices;

namespace Sy11a.Gate.Variants;

/// <summary>
/// A 1-based span over the source text of a file (case 0006 R-044, judgement).
/// Lines and columns follow SARIF's reporting convention: each value is Roslyn's
/// 0-based LinePosition line or character, plus one. Carries the head site's
/// start and end so consumers can render it or compare it with git's diff
/// ranges without touching the Roslyn types.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct HabitSpan(
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn);
