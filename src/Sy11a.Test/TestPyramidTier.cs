namespace Sy11a.Test;

// One tier of the test pyramid: the tier name (small, medium, large, exactly
// as the project declared it), the number of tests in that tier in this run,
// the share of the total (null when the total is 0) and the target percentage
// the report compares against (R-085, operator decision 4 of 2026-10-12).
internal sealed record TestPyramidTier(string Name, int Count, double? Share, int TargetPercent);
