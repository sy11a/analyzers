using System.Diagnostics;
using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// Runs the selected test projects and returns one ProjectRun per project it
// ran. The run has two phases (#1077): the PLAN is built first — the order
// of the projects, the position every project burns and the results
// directory it runs in are decided there, before the first process starts,
// so the execution phase never computes a name — and the POOL runs the plan,
// up to `--parallel` projects at once. Every project keeps its own findings
// and tool problems; the merge into the shared lists happens after the pool
// has drained, in the plan's order, so the run reports what it always
// reported.
//
// The results directory is what it always was (never the retry subdirectory,
// which holds only the failed tests' rerun); ProjectRun also carries the
// project's repository-relative path, its tier, the first run's wall time
// and the first run's TRX results, so the project-runs, pyramid and
// slowest-tests report sections (T26a, R-074 / R-085 / R-087) can be built
// without re-parsing the TRX. Every read of the directory after a run — the
// TRX of the first run and of the retry — is link-safe (#884): the
// directory is the sandbox's one writable bind, RunResultFile refuses a
// link, a FIFO and any file past the TRX bound, and a refusal is that
// project's SYT-RUN run-stop (the project stops, the remaining projects
// still run). A SYT-RUN tool problem on one project is recorded and the
// remaining projects still run; the caller reports everything at the end. A
// medium or large first run that exited 2 with failed tests in its TRX is
// retried once (R-075): TestRetryPlanner plans the filtered retry into
// <results>/retry, whose reset happens after the first run and right before
// the retry, so a file the first run left there can never be read as the
// retry's TRX. Both runs go to the outcome mapper, which decides SYT-FLAKY
// versus SYT-FAIL per failed test; the retry adds no finding and no problem
// of its own except its own refused read (#884).
internal static class TestRunner
{
    // The run without run settings: one project at a time and the default
    // memory guard. It is the shape for the callers that only need the
    // runs; the run with settings hands the wall time over as well.
    public static async Task<IReadOnlyList<ProjectRun>> RunAsync(
        IReadOnlyList<TestProject> testProjects,
        string repositoryRoot,
        string dotnetPath,
        IReadOnlySet<string>? touchedTestKeys,
        List<Finding> findings,
        List<ToolProblem> problems,
        CancellationToken cancellationToken)
    {
        TestRunOutcome outcome = await RunOutcomeAsync(
            testProjects, repositoryRoot, dotnetPath, touchedTestKeys, findings, problems,
            TestRunSettings.Default, cancellationToken).ConfigureAwait(false);

        return outcome.Runs;
    }

    // The run with the settings of the run (#1077): the pool's parallelism
    // and the memory guard the large tier waits on. The outcome carries the
    // runs in the plan's order and the wall time of the run (the report
    // reads the wall time in the slice that shows it).
    public static async Task<TestRunOutcome> RunOutcomeAsync(
        IReadOnlyList<TestProject> testProjects,
        string repositoryRoot,
        string dotnetPath,
        IReadOnlySet<string>? touchedTestKeys,
        List<Finding> findings,
        List<ToolProblem> problems,
        TestRunSettings settings,
        CancellationToken cancellationToken)
    {
        string runRoot = Path.Combine(repositoryRoot, "artifacts", "sy11a-test", "run");
        string? resetProblem = TestRunDirectory.TryReset(runRoot, repositoryRoot);
        if (resetProblem is not null)
        {
            problems.Add(new ToolProblem("SYT-RUN", $"could not reset artifacts/sy11a-test/run: {resetProblem}"));
            return new TestRunOutcome([], TimeSpan.Zero);
        }

        // The plan of the run: the order, the position of every project and
        // its results directory, decided before the first process starts.
        TestRunPlan plan = TestRunPlan.Build(testProjects, runRoot);
        TestRunContext context = new(runRoot, repositoryRoot, dotnetPath, touchedTestKeys);

        Stopwatch stopwatch = Stopwatch.StartNew();
        IReadOnlyList<ProjectRun> runs = await TestScheduler.RunAsync(
            plan, settings, ProjectRunner(context), findings, problems, cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();

        return new TestRunOutcome(runs, stopwatch.Elapsed);
    }

    // One project of the plan: what it produced. A project the plan skips
    // (its results directory is not under the run root) and a project whose
    // results directory could not be reset run nothing and report the
    // reason; every other project runs and reports its own findings and
    // tool problems. The pool calls this project run, so the run of a
    // project is the pool's own lambda and not a forwarding one.
    private static Func<TestRunPlanItem, CancellationToken, Task<TestProjectOutcome>> ProjectRunner(TestRunContext context)
    {
        return async (item, token) =>
        {
            if (item.SkipReason is { } skip)
            {
                return new TestProjectOutcome(Run: null, [], [new ToolProblem("SYT-RUN", skip)]);
            }

            if (TestRunDirectory.TryReset(item.ResultsDirectory, context.RepositoryRoot) is { } resetProblem)
            {
                string relative = Path.GetRelativePath(context.RepositoryRoot, item.ResultsDirectory);
                return new TestProjectOutcome(Run: null, [], [new ToolProblem("SYT-RUN", $"could not reset {relative}: {resetProblem}")]);
            }

            List<Finding> findings = [];
            List<ToolProblem> problems = [];
            ProjectRun run = await TestProjectRunner.RunProjectAsync(item, context, findings, problems, token).ConfigureAwait(false);

            return new TestProjectOutcome(run, findings, problems);
        };
    }
}
