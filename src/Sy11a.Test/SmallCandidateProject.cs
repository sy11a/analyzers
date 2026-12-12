namespace Sy11a.Test;

// One medium/large test project's small-candidate scan (R-086). The scan
// is the one SmallCandidateFinder produces for the same project; the
// `ProjectPath` and the `Tier` are what the rendering needs to print a
// row that orders by project and tags the tier.
internal sealed record SmallCandidateProject(string ProjectPath, string Tier, SmallCandidateScan Scan);
