namespace Sy11a.Gate.Workspace;

// The census a profile run writes under <ws>/census (R-030): the count of
// findings per rule, the count of files with findings per rule, each
// project's language version, the count of C# files in the repository,
// and the per-variant counts of each variant family the counters cover.
// Counts, rule IDs, variant ids and project names only - no code, no
// paths, no symbol names.
public sealed record CensusReport(
    IReadOnlyList<CensusRule> Rules,
    IReadOnlyList<CensusProject> Projects,
    int CSharpFiles,
    IReadOnlyList<CensusVariant> Variants);