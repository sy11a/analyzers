using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test;

// The test-method diff between the base ref and the head, over the changed
// source files: the tests that disappeared and the tests the change touched
// (added, or whose declaration lines changed). TouchedTestKeys is what the
// flaky retry (R-075) reads; ChangedLines is the changed-lines map (R-070)
// the coverage rule (R-080) evaluates the run's reports against.
// HeadProjectFiles is the head working tree's `*.csproj` paths (repository-
// relative), used by the coverage rule together with the selected test
// projects' directories to apply the deepest-owner rule from ProjectOf.
internal sealed record TestChangeAnalysis(
    IReadOnlyList<DeletedTest> DeletedTests,
    IReadOnlySet<string> TouchedTestKeys,
    ChangedLines ChangedLines,
    IReadOnlyList<string> HeadProjectFiles)
{
    // The parsed indexes behind the diff, for the vacuity gate (#1120);
    // null when no source file changed.
    public TestChangeIndexes? Indexes { get; init; }

    // One report-only SYT-DELETED note per deleted test (R-087). Notes never
    // fail the gate; they are reported whether or not tests run.
    public List<Finding> ToFindings()
    {
        List<Finding> findings = [];
        foreach (DeletedTest deleted in DeletedTests)
        {
            string message = deleted.Reason is DeletedTestReason.Skipped
                ? string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"test {deleted.Key} was disabled with Skip at {deleted.Path}:{deleted.Line}; whether that is justified is a review decision (R-073)")
                : string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"test {deleted.Key} was removed (or lost its [Fact]/[Theory]) at {deleted.Path}:{deleted.Line}; whether that is justified is a review decision (R-073)");
            findings.Add(new Finding(
                "SYT-DELETED",
                "note",
                message,
                deleted.Path,
                deleted.Line,
                1,
                deleted.Line,
                1,
                [],
                []));
        }

        return findings;
    }
}
