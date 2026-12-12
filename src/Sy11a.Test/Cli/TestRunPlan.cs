using System.Globalization;
using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The plan of a test run (#1077): the projects of the run in the run order,
// each with the position it burns and the results directory it runs in. The
// plan is built before the first process starts, so the position prefix and
// the directory name are decided here and never in the execution phase.
//
// The order is the one the sequential run used: the tier rank, then the
// project path (ordinal). With one worker the run is that run, in that
// order.
internal sealed record TestRunPlan(IReadOnlyList<TestRunPlanItem> Items)
{
    public static TestRunPlan Build(IReadOnlyList<TestProject> testProjects, string runRoot)
    {
        List<TestRunPlanItem> items = [];
        int position = 0;
        foreach (TestProject project in testProjects
            .OrderBy(p => TierLimits.Rank(p.Tier.Tier))
            .ThenBy(p => p.ProjectPath, StringComparer.Ordinal))
        {
            position++;
            items.Add(ItemOf(project, position, runRoot));
        }

        return new TestRunPlan(items);
    }

    // One item of the plan: the results directory is the project's 1-based
    // position in the run order (zero-padded to 3 digits) plus the project
    // name, so two projects can never map to the same directory and the
    // sanitized name cannot add a separator or a rooted/drive segment that
    // escapes the run root. A directory that is not under the run root is a
    // skip: the project does not run, and the run reports the reason.
    private static TestRunPlanItem ItemOf(TestProject project, int position, string runRoot)
    {
        string directoryName = position.ToString("000", CultureInfo.InvariantCulture)
            + "-" + SanitizeResultsName(project.Name);
        string resultsDirectory = Path.Combine(runRoot, directoryName);
        string? skipReason = PathHelper.IsUnder(resultsDirectory, runRoot)
            ? null
            : $"results directory for {project.Name} is not under artifacts/sy11a-test/run; the project is skipped";
        return new TestRunPlanItem(project, position, resultsDirectory, skipReason);
    }

    // Maps the project name onto [A-Za-z0-9._-]: any other character becomes
    // '_', so the name can never introduce a path separator, a drive prefix
    // or a rooted segment into the results directory path.
    internal static string SanitizeResultsName(string name) =>
        new([.. name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '_')]);
}
