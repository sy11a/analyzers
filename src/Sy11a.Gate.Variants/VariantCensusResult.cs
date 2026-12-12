namespace Sy11a.Gate.Variants;

/// <summary>
/// The census over one set of `Compilations` (case 0006 R-030, K4): the
/// count of distinct C# files the counts walked over, and one row per
/// variant family the registry covers. Owns its types so the variant
/// layer does not need to depend on the gate's workspace types or on
/// `VerdictCompilations`: callers pass their compilations in (any source
/// of `Compilation`s - lint's `VerdictCompilations.All`, arch's
/// `LoadedProject`s, a test - and a target repository root) and shape
/// the result into the gate's `CensusReport` themselves.
/// </summary>
public sealed record VariantCensusResult(int CSharpFiles, IReadOnlyList<VariantFamilyCount> Families);