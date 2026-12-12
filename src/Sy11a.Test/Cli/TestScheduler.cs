using System.Globalization;
using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The pool of the run (#1077): up to `Parallel` projects run at once, and
// the outcomes are merged into the shared findings and problems in the
// plan's order once the pool has drained. The scheduler never starts a
// process itself: it calls TestProjectRunner, which goes through
// TestProcessRunner — the bwrap `--die-with-parent` rule (R-7) stays with
// the one place that starts a process.
//
// Three rules shape the pool:
// - the sliding pool: the scheduler alone starts projects and keeps the
//   list of the running ones; when `Parallel` run it waits for the first to
//   finish, so a project starts as soon as a running one is done (and never
//   more than `Parallel` run at once). It shares no disposable with a
//   project;
// - the run-alone barrier (R-3.4): a project that runs alone waits for the
//   running projects to finish, and no new project starts until it is done;
// - the cancellation (R-8): the one token goes to every project, and the
//   run's own cancellation is rethrown after the pool has drained — it never
//   becomes a project's problem, it is the run's own. A project that fails
//   with anything else before the drain ends wins over it: a SIGTERM and a
//   failure that happens before the pool has drained answer with the
//   failure, whichever of the two came first.
//
// The memory guard is the fourth rule: a large-tier project waits for the
// machine's memory before it starts (the guard fails open, so the wait is
// bounded). A wait that ends on the run's own cancellation names itself
// in the report as an SYT-TIMEOUT problem: it is the run's problem (the
// wait was the reason the run stopped), not a project's.
//
// A cancelled run keeps what it has (#1245): the projects that finished
// before the cancellation, or while the pool drained after it, keep their
// findings and problems (a failure that already happened must not be
// lost), and the run names its cancellation once as an SYT-TIMEOUT
// problem of its own — a cancelled run is never a clean run, whatever
// ended it.
internal static class TestScheduler
{
    // The pool with the project run handed in: the seam that lets a test
    // drive the pool, the barrier, the guard and the cancellation without a
    // test process.
    internal static async Task<IReadOnlyList<ProjectRun>> RunAsync(
        TestRunPlan plan,
        TestRunSettings settings,
        Func<TestRunPlanItem, CancellationToken, Task<TestProjectOutcome>> runProject,
        List<Finding> findings,
        List<ToolProblem> problems,
        CancellationToken cancellationToken)
    {
        TestProjectOutcome?[] outcomes = new TestProjectOutcome?[plan.Items.Count];
        List<ScheduledRun> running = [];
        int width = Math.Max(1, settings.Parallel);

        // The shared state of the guarded starts of this run: the problems
        // the run reports, the run's own token and the one-time marker of
        // the run's timeout problem (see `GuardState`).
        GuardState guard = new(problems, cancellationToken);

        // The projects run under a token of the scheduler's own: a failure
        // that is not a cancellation cancels the siblings (they finish early
        // and the drain below waits for them) before the failure leaves.
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken token = linked.Token;

        try
        {
            await RunPoolAsync(plan, settings, runProject, guard, running, outcomes, width, token).ConfigureAwait(false);

            // Projects that ignore the token can all finish normally after the cancellation: the run is still cancelled.
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (guard.RunCancelled)
        {
            // The run's own cancellation (the SIGTERM that ended the run):
            // the siblings are told to stop, and the cancellation leaves
            // unless a sibling's failure answers the run instead.
            await linked.CancelAsync().ConfigureAwait(false);
            await DrainCancelledRunAsync(running, outcomes, findings, problems, guard).ConfigureAwait(false);
            throw;
        }
        catch
        {
            // A failure, or a cancellation that is not the run's own (the
            // pool stopped the siblings): the siblings are told to stop.
            await linked.CancelAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            // Whatever left the loop (a cancellation, a failure), the
            // projects that still run finish before the scheduler returns
            // (R-8): no process is left behind, and the exception that is
            // on its way out stays the run's answer. The run's own
            // cancellation has drained the pool already, so this drain
            // finds nothing left to wait for then.
            _ = await DrainQuietlyAsync(running, outcomes).ConfigureAwait(false);
        }

        return Merge(outcomes, findings, problems);
    }

    // The pool's loop: the projects of the plan start one after the other
    // (the sliding pool and the run-alone barrier decide when the next one
    // starts), the run's own token is checked before every start, and the
    // pool drains when the plan is done.
    private static async Task RunPoolAsync(
        TestRunPlan plan,
        TestRunSettings settings,
        Func<TestRunPlanItem, CancellationToken, Task<TestProjectOutcome>> runProject,
        GuardState guard,
        List<ScheduledRun> running,
        TestProjectOutcome?[] outcomes,
        int width,
        CancellationToken token)
    {
        foreach (TestRunPlanItem item in plan.Items)
        {
            token.ThrowIfCancellationRequested();

            if (item.Project.RunAlone)
            {
                // The run-alone barrier (R-3.4): the running projects
                // finish first, the project runs alone, and no new
                // project starts until it is done (the scheduler is the
                // only one that starts a project, and it starts none
                // while this one runs).
                await DrainAsync(running, outcomes).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                outcomes[item.Position - 1] = await RunGuardedAsync(item, settings, runProject, guard, othersRunning: false, token).ConfigureAwait(false);
                continue;
            }

            await StartPooledAsync(item, settings, runProject, guard, running, outcomes, width, token).ConfigureAwait(false);
        }

        // The pool drains: every project that runs is awaited, so the run's
        // answer leaves the scheduler with no process behind.
        await DrainAsync(running, outcomes).ConfigureAwait(false);
    }

    // The drain of a cancelled run. A sibling that failed at the same
    // instant may have lost the race to the cancellation: its failure is
    // the run's answer then, the way a failure that wins the race is, and
    // it leaves here — the run is not reported as cancelled, and the
    // cancellation (a SIGTERM, say) is not reported separately. Otherwise
    // the run keeps what it has, and the caller rethrows the cancellation.
    private static async Task DrainCancelledRunAsync(
        List<ScheduledRun> running,
        TestProjectOutcome?[] outcomes,
        List<Finding> findings,
        List<ToolProblem> problems,
        GuardState guard)
    {
        if (await DrainQuietlyAsync(running, outcomes).ConfigureAwait(false) is { } failed)
        {
            // The await of the failed project rethrows its own failure,
            // with its own stack.
            _ = await failed.ConfigureAwait(false);
        }

        KeepCancelledRun(outcomes, findings, problems, guard, outcomes.Length);
    }

    // The answer of a cancelled run: the findings and the problems of the
    // projects that finished go into the shared lists in the plan's order
    // (the same merge the success path uses), so the report of a cancelled
    // run does not lose a failure that already happened, and the run names
    // its cancellation once as an SYT-TIMEOUT problem of its own.
    private static void KeepCancelledRun(
        TestProjectOutcome?[] outcomes,
        List<Finding> findings,
        List<ToolProblem> problems,
        GuardState guard,
        int planned)
    {
        _ = Merge(outcomes, findings, problems);

        // The projects that finished are the ones the report carries.
        int ran = outcomes.Count(outcome => outcome is not null);
        guard.RecordTimeout(string.Create(
            CultureInfo.InvariantCulture,
            $"the run was cancelled before it finished ({ran} of {planned} projects ran)"));
    }

    // The pool slides: while `width` projects run, the scheduler waits for
    // the first to finish, so the next project of the plan starts as soon as
    // a running one is done. The count of the running list is the pool's
    // only state — no disposable is shared with a pooled task. The guard
    // applies when another project runs. A sibling that finishes after the
    // run was cancelled must not open a slot for the next project, so the
    // token is re-checked before the start.
    private static async Task StartPooledAsync(
        TestRunPlanItem item,
        TestRunSettings settings,
        Func<TestRunPlanItem, CancellationToken, Task<TestProjectOutcome>> runProject,
        GuardState guard,
        List<ScheduledRun> running,
        TestProjectOutcome?[] outcomes,
        int width,
        CancellationToken token)
    {
        while (running.Count >= width)
        {
            await HarvestFirstAsync(running, outcomes).ConfigureAwait(false);
        }

        token.ThrowIfCancellationRequested();

        running.Add(new ScheduledRun(
            item.Position - 1,
            RunGuardedAsync(item, settings, runProject, guard, othersRunning: running.Exists(entry => !entry.Work.IsCompleted), token)));
    }

    // The project itself: the memory guard first, then the run. The guard
    // protects a project from a machine that other projects of this run
    // already load, so it applies only when another project is running
    // (`othersRunning`): a run of one at a time, and a run-alone project
    // that starts after the drain, never wait — the serial run is the serial
    // loop. A large-tier project waits for the machine's memory, and the
    // wait is bounded. A project the plan skips never starts, so it never
    // waits for memory either.
    private static async Task<TestProjectOutcome> RunGuardedAsync(
        TestRunPlanItem item,
        TestRunSettings settings,
        Func<TestRunPlanItem, CancellationToken, Task<TestProjectOutcome>> runProject,
        GuardState guard,
        bool othersRunning,
        CancellationToken cancellationToken)
    {
        if (item.SkipReason is null)
        {
            await GuardStartAsync(item, settings, guard, othersRunning, cancellationToken).ConfigureAwait(false);
        }

        // A run cancelled while the project waited for memory does not start
        // the project: the wait may have ended on the memory, not on the
        // token.
        cancellationToken.ThrowIfCancellationRequested();
        return await runProject(item, cancellationToken).ConfigureAwait(false);
    }

    // A start with other projects running waits for the memory; a lone
    // start does not wait, but it stamps its start all the same, so the
    // next large project lets it settle before it reads the memory.
    //
    // The threshold the project waits for: the override the command line
    // gave wins for every project (the parser carries it as it is: null
    // means none was given); a run without one lets every project wait on
    // its own threshold.
    private static async Task GuardStartAsync(
        TestRunPlanItem item,
        TestRunSettings settings,
        GuardState guard,
        bool othersRunning,
        CancellationToken cancellationToken)
    {
        string tier = item.Project.Tier.Tier;
        if (othersRunning)
        {
            try
            {
                long thresholdBytes = settings.MemoryThresholdOverride ?? item.Project.MemoryThresholdBytes;
                _ = await settings.MemoryGuard.WaitForCapacityAsync(tier, cancellationToken, thresholdBytes).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (guard.RunCancelled)
            {
                // The run was cancelled while the project waited for the
                // machine's memory: the wait is the reason the run stopped,
                // so the report names it as an SYT-TIMEOUT problem. The
                // rethrow keeps the cancellation the run's answer (the
                // project never starts).
                guard.RecordTimeout($"the run was cancelled while waiting for memory for the {tier} tier");
                throw;
            }

            return;
        }

        await settings.MemoryGuard.NoteStartAsync(tier).ConfigureAwait(false);
    }

    // The pool drains: every project that runs is awaited, so no process is
    // left behind when the run's answer leaves the scheduler. The projects
    // are harvested one by one as they finish, so the first failure or
    // cancellation leaves here at once (the caller then cancels the siblings
    // and waits for them) instead of waiting behind a sibling that only the
    // cancellation can end.
    private static async Task DrainAsync(
        List<ScheduledRun> running,
        TestProjectOutcome?[] outcomes)
    {
        while (running.Count > 0)
        {
            await HarvestFirstAsync(running, outcomes).ConfigureAwait(false);
        }
    }

    // The first running project to finish is harvested: its outcome is
    // stored, and its own cancellation or failure leaves here.
    private static async Task HarvestFirstAsync(
        List<ScheduledRun> running,
        TestProjectOutcome?[] outcomes)
    {
        Task<TestProjectOutcome> first = await Task.WhenAny(WorkOf(running)).ConfigureAwait(false);
        outcomes[Detach(running, first)] = await first.ConfigureAwait(false);
    }

    // The pool drains on the way out: every project that still runs is
    // awaited, and nothing it threw is rethrown here — the caller decides
    // what the run's answer is. The projects are harvested as they finish:
    // a project that ran to completion during the drain keeps its outcome,
    // so a cancelled run reports it, and a project that ends on the
    // cancellation has no outcome. The answer is the first project of the
    // drain that failed (a project task faults only on a failure that is
    // not a cancellation: a cancellation ends it as cancelled), or null
    // when none did. Among several faulted siblings the first to fault in
    // completion order wins; the later faults are observed and dropped.
    private static async Task<Task<TestProjectOutcome>?> DrainQuietlyAsync(
        List<ScheduledRun> running,
        TestProjectOutcome?[] outcomes)
    {
        Task<TestProjectOutcome>? failed = null;
        while (running.Count > 0)
        {
            Task<TestProjectOutcome> first = await Task.WhenAny(WorkOf(running)).ConfigureAwait(false);
            int index = Detach(running, first);
            if (first.IsCompletedSuccessfully)
            {
                outcomes[index] = await first.ConfigureAwait(false);
            }
            else if (first.IsFaulted)
            {
                _ = first.Exception;
                failed ??= first;
            }
        }

        return failed;
    }

    // The finished project leaves the running list: its place in the plan
    // is where its outcome goes.
    private static int Detach(List<ScheduledRun> running, Task<TestProjectOutcome> finished)
    {
        int at = running.FindIndex(entry => ReferenceEquals(entry.Work, finished));
        int index = running[at].Index;
        running.RemoveAt(at);
        return index;
    }

    // The tasks of the running projects, in the order they started.
    private static List<Task<TestProjectOutcome>> WorkOf(List<ScheduledRun> running)
    {
        List<Task<TestProjectOutcome>> tasks = [];
        foreach (ScheduledRun entry in running)
        {
            tasks.Add(entry.Work);
        }

        return tasks;
    }

    // The merge: every project's own findings and problems go into the
    // shared lists in the plan's order — the pool finished in any order, the
    // run reports in the plan's — and the runs come back in the same order.
    private static IReadOnlyList<ProjectRun> Merge(
        TestProjectOutcome?[] outcomes,
        List<Finding> findings,
        List<ToolProblem> problems)
    {
        List<ProjectRun> runs = [];
        foreach (TestProjectOutcome? outcome in outcomes)
        {
            if (outcome is null)
            {
                continue;
            }

            findings.AddRange(outcome.Findings);
            problems.AddRange(outcome.Problems);
            if (outcome.Run is { } run)
            {
                runs.Add(run);
            }
        }

        return runs;
    }

    // A project of the plan that runs: its place in the plan and its task.
    private sealed record ScheduledRun(int Index, Task<TestProjectOutcome> Work);

    // The shared state of the guarded starts of one run. It exists because
    // the guarded starts run in the pool's threads: the run's problems and
    // the one-time marker of the run's timeout problem have to be shared
    // between them, and the marker keeps the run's report at one problem
    // (the pool can hold two large projects, and both waits end on the
    // same cancellation).
    private sealed class GuardState(List<ToolProblem> problems, CancellationToken runToken)
    {
        private int _timeoutRecorded;

        // The run itself was cancelled (the SIGTERM that ended the run).
        // A wait that ends because the pool stopped the siblings after a
        // failure is not a timeout: the pool's own token is cancelled
        // then, but the run's token is not.
        public bool RunCancelled => runToken.IsCancellationRequested;

        // The run's one timeout problem: the cancelled memory wait names
        // itself, and a cancellation that ended the run any other way
        // names the run. One for the run: the first one adds it, the
        // others find the marker taken and add nothing.
        public void RecordTimeout(string message)
        {
            if (Interlocked.Exchange(ref _timeoutRecorded, 1) is not 0)
            {
                return;
            }

            problems.Add(new ToolProblem("SYT-TIMEOUT", message));
        }
    }
}
