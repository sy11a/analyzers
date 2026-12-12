namespace Sy11a.Test;

// One project's small-candidates scan (R-086). `TestClassCount` is the
// number of test classes SmallCandidateFinder counted (the denominator
// on the report); `Candidates` is the ordered list of classes whose
// walk found no small-tier banned symbol (the numerator).
internal sealed record SmallCandidateScan(int TestClassCount, IReadOnlyList<SmallCandidate> Candidates);
