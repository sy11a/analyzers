namespace Sy11a.Test;

// One timed test row (R-087, #409): the test name, the project path, the tier
// and the recorded duration. The report's "Slowest tests" table shows the
// duration only — one test against the project-wide tier limit reads as
// headroom that is not there; the limit's share is in "Project runs" (R-074).
// Duration is nullable: rows without a duration are dropped by
// SlowestTests.Select.
internal sealed record TimedTest(
    string TestName,
    string ProjectPath,
    string Tier,
    TimeSpan? Duration);
