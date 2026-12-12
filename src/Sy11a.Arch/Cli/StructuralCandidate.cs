namespace Sy11a.Arch.Cli;

// One row of the structural-candidates list (D21): two types that share a base type or
// interface and whose member-name Jaccard similarity is >= the policy threshold. The score
// is the raw ratio; the report renders it to three decimals.
//
// `RootTypeId` and `OtherTypeId` are the documentation ids (`T:...`) of the two types;
// the pack's reuse section names each item after them.
internal sealed record StructuralCandidate(
    string RootTypeId,
    string RootRelative,
    string RootDisplay,
    string OtherTypeId,
    string OtherRelative,
    string OtherDisplay,
    double Score);