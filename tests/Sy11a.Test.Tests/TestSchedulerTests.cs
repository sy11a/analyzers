using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The pool of the test run (#1077): the sequential order and output at --parallel 1, at most N projects at once, the
// run-alone barrier, the bounded memory guard, the cancellation rethrown after the drain, and the merge in plan order.
// The project run is handed in (the scheduler's seam), so no test process starts.
public sealed class TestSchedulerTests
{
    private const string RunRoot = "/repo/artifacts/sy11a-test/run";

    private const long Gigabyte = 1024L * 1024 * 1024;

    private static readonly TestMemoryGuard _noGuard = new(0, new AutoAdvanceClock());

    private static TestProject Project(string name, string tier = "small", bool runAlone = false)
        => new(name, $"/repo/{name}/{name}.csproj", $"{name}/{name}.csproj", "/x.dll", new TestTierLimit(tier, 1, "1m"), runAlone);

    private static TestRunSettings Settings(int parallel, TestMemoryGuard guard)
        => new(parallel, guard);

    private static TestRunSettings Plain(int parallel)
        => new(parallel, _noGuard);

    private static TestProjectOutcome Outcome(TestRunPlanItem item)
    {
        return new TestProjectOutcome(
            new ProjectRun(item.ResultsDirectory, item.Project.RepoRelativePath, item.Project.Tier.Tier, TimeSpan.Zero, []),
            [new Finding("F-" + item.Project.Name, "error", "m", "a.cs", 1, 1, 1, 2, [], [])],
            [new ToolProblem("P-" + item.Project.Name, "m")]);
    }

    // The run, with the moment it left the scheduler written into the probe's event order as "returned".
    private static async Task<bool> EndsCancelledNotingAsync(Probe probe, Func<Task> start)
    {
        try
        {
            return await EndsWithAsync<OperationCanceledException>(start);
        }
        finally
        {
            probe.Note("returned");
        }
    }

    private static async Task<bool> EndsWithAsync<TException>(Func<Task> start)
        where TException : Exception
    {
        try
        {
            await start();
            return false;
        }
        catch (TException)
        {
            return true;
        }
    }

    // Lets the scheduler run until it has nothing left to do without an event of the test: a bounded number of yields.
    private static async Task SettleAsync()
    {
        for (int i = 0; i < 100; i++)
        {
            await Task.Yield();
        }
    }

    // What the pooled "projects" did, seen from the test: the events in order, how many ran at once, and one gate per
    // project the test can open. A project that has a gate waits at it.
    private sealed class Probe
    {
        private readonly Lock _lock = new();
        private readonly List<string> _events = [];
        private readonly Dictionary<string, SemaphoreSlim> _gates = [with(StringComparer.Ordinal)];
        private readonly Dictionary<string, TaskCompletionSource> _waiters = [with(StringComparer.Ordinal)];
        private int _active;

        public int MaxActive { get; private set; }

        public int ActiveWhenStarted { get; private set; } = -1;

        public string[] Events
        {
            get
            {
                lock (_lock)
                {
                    return [.. _events];
                }
            }
        }

        public void GateOn(string name) => _gates[name] = new SemaphoreSlim(0);

        public void Open(string name) => _ = _gates[name].Release();

        // The test's own marker in the event order (for example the moment the scheduler returned).
        public void Note(string name)
        {
            lock (_lock)
            {
                Record(name);
            }
        }

        public async Task<TestProjectOutcome> RunAsync(TestRunPlanItem item, CancellationToken token)
        {
            string name = item.Project.Name;
            lock (_lock)
            {
                Record("start " + name);
                ActiveWhenStarted = _active;
                _active++;
                MaxActive = Math.Max(MaxActive, _active);
            }

            if (_gates.TryGetValue(name, out SemaphoreSlim? gate))
            {
                await gate.WaitAsync(token);
            }

            await Task.Yield();
            lock (_lock)
            {
                _active--;
                Record("end " + name);
            }

            return Outcome(item);
        }

        // The event's own completion source: done once the event was recorded. The caller waits for it bounded by the
        // test's cancellation token (the tier timeout), so an event that never comes fails the row instead of hanging the run.
        public Task UntilAsync(string expected)
        {
            lock (_lock)
            {
                if (!_waiters.TryGetValue(expected, out TaskCompletionSource? waiter))
                {
                    waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _waiters[expected] = waiter;
                }

                if (_events.Contains(expected, StringComparer.Ordinal))
                {
                    _ = waiter.TrySetResult();
                }

                return waiter.Task;
            }
        }

        // Called with the lock held.
        private void Record(string name)
        {
            _events.Add(name);
            if (!_waiters.TryGetValue(name, out TaskCompletionSource? waiter))
            {
                return;
            }

            _ = waiter.TrySetResult();
        }
    }

    [Fact]
    public async Task Parallel_one_runs_one_project_at_a_time_in_the_plan_order_and_reports_in_that_orderAsync()
    {
        // Names are not in path order and the tiers are mixed: the plan order is the tier rank, then the path.
        TestRunPlan plan = TestRunPlan.Build([Project("B.L", "large"), Project("A.S"), Project("C.S"), Project("A.M", "medium")], RunRoot);
        Probe probe = new();
        List<Finding> findings = [];
        List<ToolProblem> problems = [];

        IReadOnlyList<ProjectRun> runs = await TestScheduler.RunAsync(
            plan, Plain(1), async (item, token) => await probe.RunAsync(item, token), findings, problems, TestContext.Current.CancellationToken);

        string[] expected = ["A.S", "C.S", "A.M", "B.L"];
        Assert.Equal(expected.SelectMany(n => new[] { "start " + n, "end " + n }), probe.Events, StringComparer.Ordinal);
        Assert.Equal(1, probe.MaxActive);
        Assert.Equal(expected.Select(n => "F-" + n), findings.Select(f => f.RuleId), StringComparer.Ordinal);
        Assert.Equal(expected.Select(n => "P-" + n), problems.Select(p => p.Id), StringComparer.Ordinal);
        Assert.Equal(4, runs.Count);
        Assert.Equal(["001-A.S", "002-C.S", "003-A.M", "004-B.L"], plan.Items.Select(i => Path.GetFileName(i.ResultsDirectory)), StringComparer.Ordinal);
    }

    [Fact]
    public async Task Parallel_n_runs_at_most_n_projects_at_once_and_starts_the_next_as_soon_as_one_finishesAsync()
    {
        TestRunPlan plan = TestRunPlan.Build([Project("P1"), Project("P2"), Project("P3"), Project("P4"), Project("P5")], RunRoot);
        Probe probe = new();
        foreach (TestRunPlanItem item in plan.Items)
        {
            probe.GateOn(item.Project.Name);
        }

        Task<IReadOnlyList<ProjectRun>> run = TestScheduler.RunAsync(
            plan, Plain(3), async (item, token) => await probe.RunAsync(item, token), [], [], TestContext.Current.CancellationToken);

        await probe.UntilAsync("start P3").WaitAsync(TestContext.Current.CancellationToken);
        await SettleAsync();
        Assert.Equal(["start P1", "start P2", "start P3"], probe.Events, StringComparer.Ordinal);

        // P2 finishes: the pool slides, P4 starts while P1 and P3 still run.
        probe.Open("P2");
        await probe.UntilAsync("start P4").WaitAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(probe.Events, e => e is "end P1" or "end P3");

        foreach (TestRunPlanItem item in plan.Items)
        {
            probe.Open(item.Project.Name);
        }

        IReadOnlyList<ProjectRun> runs = await run;
        Assert.Equal(3, probe.MaxActive);
        Assert.Equal(5, runs.Count);
    }

    [Fact]
    public async Task A_run_alone_project_waits_for_the_running_ones_and_nothing_starts_while_it_runsAsync()
    {
        TestRunPlan plan = TestRunPlan.Build([Project("A"), Project("B"), Project("C", runAlone: true), Project("D"), Project("E")], RunRoot);
        Probe probe = new();
        probe.GateOn("B");
        probe.GateOn("C");

        Task<IReadOnlyList<ProjectRun>> run = TestScheduler.RunAsync(
            plan, Plain(4), async (item, token) => await probe.RunAsync(item, token), [], [], TestContext.Current.CancellationToken);

        // A ends, B holds: the barrier keeps C back, and D and E wait behind it.
        await probe.UntilAsync("end A").WaitAsync(TestContext.Current.CancellationToken);
        await SettleAsync();
        Assert.DoesNotContain(probe.Events, e => e is "start C" or "start D");

        probe.Open("B");
        await probe.UntilAsync("start C").WaitAsync(TestContext.Current.CancellationToken);
        await SettleAsync();

        // C started with nothing else running, and D and E wait while it runs.
        Assert.Equal(0, probe.ActiveWhenStarted);
        Assert.DoesNotContain(probe.Events, e => e is "start D" or "start E");

        probe.Open("C");
        IReadOnlyList<ProjectRun> runs = await run;
        Assert.Equal(5, runs.Count);
        string[] events = probe.Events;
        Assert.True(Array.IndexOf(events, "end B") < Array.IndexOf(events, "start C"));
        Assert.True(Array.IndexOf(events, "end C") < Array.IndexOf(events, "start D"));
    }

    [Fact]
    public async Task The_guard_holds_a_large_project_for_a_short_machine_for_a_bounded_time_then_starts_it_anywayAsync()
    {
        AutoAdvanceClock clock = new();
        TestRunPlan plan = TestRunPlan.Build([Project("S"), Project("L", "large")], RunRoot);
        Dictionary<string, TimeSpan> startedAt = [with(StringComparer.Ordinal)];
        using SemaphoreSlim holdS = new(0);

        // S is still running when L comes up (two at once), so the guard applies to L. A machine that can never have
        // this much free memory: the guard waits out its whole budget, then L starts anyway and lets S go.
        IReadOnlyList<ProjectRun> runs = await TestScheduler.RunAsync(
            plan,
            Settings(2, new TestMemoryGuard(long.MaxValue, () => 0L, clock)),
            async (item, token) =>
            {
                startedAt[item.Project.Name] = clock.Elapsed;
                if (item.Project.Name is "S")
                {
                    await holdS.WaitAsync(token);
                }
                else
                {
                    _ = holdS.Release();
                }

                return Outcome(item);
            },
            [], [], TestContext.Current.CancellationToken);

        Assert.Equal(2, runs.Count);
        Assert.Equal(TimeSpan.Zero, startedAt["S"]);
        Assert.True(startedAt["L"] >= TimeSpan.FromMinutes(5), $"the large project started after {startedAt["L"]}");
        Assert.True(startedAt["L"] < TimeSpan.FromMinutes(6), $"the wait was not bounded: {startedAt["L"]}");
    }

    // When the large project L starts while S still runs, on a machine with `freeBytes` free, under a guard of
    // `guardBytes` and the run's `overrideBytes`; L's project threshold is `projectBytes`.
    private static async Task<TimeSpan> LargeStartAsync(long projectBytes, long freeBytes, long guardBytes = TestMemoryGuard.DefaultThresholdBytes, long? overrideBytes = null)
    {
        AutoAdvanceClock clock = new();
        TestProject large = Project("L", "large") with { MemoryThresholdBytes = projectBytes };
        TestRunPlan plan = TestRunPlan.Build([Project("S"), large], RunRoot);
        Dictionary<string, TimeSpan> startedAt = [with(StringComparer.Ordinal)];
        using SemaphoreSlim holdS = new(0);

        _ = await TestScheduler.RunAsync(
            plan,
            new TestRunSettings(2, new TestMemoryGuard(guardBytes, () => freeBytes, clock), overrideBytes),
            async (item, token) =>
            {
                startedAt[item.Project.Name] = clock.Elapsed;
                if (item.Project.Name is "S")
                {
                    await holdS.WaitAsync(token);
                }
                else
                {
                    _ = holdS.Release();
                }

                return Outcome(item);
            },
            [], [], TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.Zero, startedAt["S"]);
        return startedAt["L"];
    }

    // #1284: a project that records 2048 MB waits for 2 GB, so 3 GB free start it at once.
    [Fact]
    public async Task A_large_project_with_a_2_GB_threshold_starts_at_once_on_3_GB_freeAsync()
        => Assert.Equal(TimeSpan.Zero, await LargeStartAsync(projectBytes: 2 * Gigabyte, freeBytes: 3 * Gigabyte));

    // #1284: without a threshold of its own the project waits for the 6 GB default: held for the bounded wait.
    [Fact]
    public async Task A_large_project_without_a_threshold_waits_for_the_6_GB_defaultAsync()
    {
        TimeSpan started = await LargeStartAsync(projectBytes: TestMemoryGuard.DefaultThresholdBytes, freeBytes: 3 * Gigabyte);

        Assert.True(started >= TimeSpan.FromMinutes(5), $"the large project started after {started}");
        Assert.True(started < TimeSpan.FromMinutes(6), $"the wait was not bounded: {started}");
    }

    // #1284: the run's override still wins over the project's threshold.
    [Fact]
    public async Task The_runs_override_wins_over_the_project_thresholdAsync()
    {
        TimeSpan started = await LargeStartAsync(projectBytes: 2 * Gigabyte, freeBytes: 3 * Gigabyte, overrideBytes: 4 * Gigabyte);

        Assert.True(started >= TimeSpan.FromMinutes(5), $"the large project started after {started}");
        Assert.True(started < TimeSpan.FromMinutes(6), $"the wait was not bounded: {started}");
    }

    // #1284: an override under the project's threshold wins too: the project starts at once.
    [Fact]
    public async Task A_lower_override_wins_over_a_higher_project_thresholdAsync()
        => Assert.Equal(TimeSpan.Zero, await LargeStartAsync(projectBytes: 8 * Gigabyte, freeBytes: 3 * Gigabyte, overrideBytes: 2 * Gigabyte));

    // Minor 7 (#1284 review): only the run's override wins over the project's threshold; a guard built with a
    // threshold other than the default is no second override, so the project waits on its own 2 GB.
    [Fact]
    public async Task A_guard_with_a_non_default_threshold_is_no_override_of_the_project_thresholdAsync()
        => Assert.Equal(TimeSpan.Zero, await LargeStartAsync(projectBytes: 2 * Gigabyte, freeBytes: 3 * Gigabyte, guardBytes: 4 * Gigabyte));

    // Minor 7: the override wins for every project, whatever its own threshold, the 6 GB default included.
    [Theory]
    [InlineData(512L * 1024 * 1024)]
    [InlineData(2L * 1024 * 1024 * 1024)]
    [InlineData(TestMemoryGuard.DefaultThresholdBytes)]
    [InlineData(16L * 1024 * 1024 * 1024)]
    public async Task The_runs_override_wins_for_every_project_thresholdAsync(long projectBytes)
    {
        TimeSpan held = await LargeStartAsync(projectBytes, freeBytes: 5 * Gigabyte, guardBytes: 6 * Gigabyte, overrideBytes: 6 * Gigabyte);
        TimeSpan started = await LargeStartAsync(projectBytes, freeBytes: 5 * Gigabyte, guardBytes: 4 * Gigabyte, overrideBytes: 4 * Gigabyte);

        Assert.True(held >= TimeSpan.FromMinutes(5), $"the large project started after {held}");
        Assert.Equal(TimeSpan.Zero, started);
    }

    [Fact]
    public async Task One_at_a_time_never_waits_for_memory_even_when_the_guard_would_holdAsync()
    {
        AutoAdvanceClock clock = new();
        TestRunPlan plan = TestRunPlan.Build([Project("S"), Project("L", "large")], RunRoot);

        _ = await TestScheduler.RunAsync(
            plan, Settings(1, new TestMemoryGuard(long.MaxValue, () => 0L, clock)), async (item, _) => await Task.FromResult(Outcome(item)),
            [], [], TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
    }

    [Fact]
    public async Task A_finished_sibling_that_is_not_yet_harvested_does_not_hold_a_large_project_for_memoryAsync()
    {
        AutoAdvanceClock clock = new();
        TestRunPlan plan = TestRunPlan.Build([Project("S"), Project("L", "large")], RunRoot);

        // S finishes at once but stays in the pool's list until the next harvest (the pool is two wide): nothing runs
        // when L comes up, so the guard must not wait.
        _ = await TestScheduler.RunAsync(
            plan, Settings(2, new TestMemoryGuard(long.MaxValue, () => 0L, clock)), async (item, _) => await Task.FromResult(Outcome(item)),
            [], [], TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
    }

    [Fact]
    public async Task A_large_project_with_nothing_else_running_starts_at_once_at_any_widthAsync()
    {
        AutoAdvanceClock clock = new();
        TestMemoryGuard hold = new(long.MaxValue, () => 0L, clock);

        // The first project of a pool, and a run-alone project that starts after the drain: nothing else runs.
        _ = await TestScheduler.RunAsync(
            TestRunPlan.Build([Project("L", "large")], RunRoot), Settings(2, hold),
            async (item, _) => await Task.FromResult(Outcome(item)), [], [], TestContext.Current.CancellationToken);
        _ = await TestScheduler.RunAsync(
            TestRunPlan.Build([Project("S"), Project("L", "large", runAlone: true)], RunRoot), Settings(2, hold),
            async (item, _) => await Task.FromResult(Outcome(item)), [], [], TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
    }

    [Fact]
    public async Task A_lone_large_start_stamps_the_guard_so_the_next_large_project_waits_for_the_settleAsync()
    {
        AutoAdvanceClock clock = new();
        TestRunPlan plan = TestRunPlan.Build([Project("L1", "large"), Project("L2", "large")], RunRoot);
        Dictionary<string, TimeSpan> startedAt = [with(StringComparer.Ordinal)];
        using SemaphoreSlim holdFirst = new(0);

        // L1 starts alone (nothing runs, no guard wait); L2 comes up while L1 still runs, on a machine with
        // plenty of memory: it must still let L1's start settle before it reads.
        _ = await TestScheduler.RunAsync(
            plan,
            Settings(2, new TestMemoryGuard(1, () => long.MaxValue, clock)),
            async (item, token) =>
            {
                startedAt[item.Project.Name] = clock.Elapsed;
                if (item.Project.Name is "L1")
                {
                    await holdFirst.WaitAsync(token);
                }
                else
                {
                    _ = holdFirst.Release();
                }

                return Outcome(item);
            },
            [], [], TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.Zero, startedAt["L1"]);
        Assert.Equal(TimeSpan.FromSeconds(10), startedAt["L2"]);
    }

    [Fact]
    public async Task A_failing_project_cancels_the_running_siblings_and_its_failure_leaves_after_the_drainAsync()
    {
        TestRunPlan plan = TestRunPlan.Build([Project("A"), Project("B")], RunRoot);
        Probe probe = new();
        probe.GateOn("B");
        bool siblingCancelled = false;

        Task<bool> ended = EndsWithAsync<InvalidOperationException>(async () => await TestScheduler.RunAsync(
            plan,
            Plain(2),
            async (item, token) =>
            {
                if (item.Project.Name is "A")
                {
                    await probe.UntilAsync("start B").WaitAsync(TestContext.Current.CancellationToken);
                    throw new InvalidOperationException("A failed");
                }

                try
                {
                    return await probe.RunAsync(item, token);
                }
                catch (OperationCanceledException)
                {
                    siblingCancelled = true;
                    throw;
                }
            },
            [], [], TestContext.Current.CancellationToken));

        // B has no one to open its gate: only the cancellation can end it.
        Assert.True(await ended);
        Assert.True(siblingCancelled);
    }

    [Fact]
    public async Task The_guard_does_not_wait_when_the_memory_is_thereAsync()
    {
        AutoAdvanceClock clock = new();
        TestRunPlan plan = TestRunPlan.Build([Project("L", "large")], RunRoot);

        _ = await TestScheduler.RunAsync(
            plan, Settings(1, new TestMemoryGuard(0, clock)), async (item, _) => await Task.FromResult(Outcome(item)),
            [], [], TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
    }

    [Fact]
    public async Task A_cancellation_is_rethrown_only_after_the_running_projects_have_finishedAsync()
    {
        TestRunPlan plan = TestRunPlan.Build([Project("A"), Project("B"), Project("C")], RunRoot);
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Probe probe = new();
        probe.GateOn("A");
        probe.GateOn("B");

        // A's gate honours the token (it ends cancelled); B ignores it, so only B's gate lets it end.
        Task<bool> endsCancelled = EndsCancelledNotingAsync(probe, async () => await TestScheduler.RunAsync(
            plan,
            Plain(2),
            async (item, token) => await probe.RunAsync(item, item.Project.Name is "A" ? token : CancellationToken.None),
            [], [], cts.Token));

        await probe.UntilAsync("start B").WaitAsync(TestContext.Current.CancellationToken);
        await cts.CancelAsync();

        // Whether the scheduler sees A's cancellation or B's end first, B still runs until its gate opens: the
        // scheduler cannot have returned before "end B", and C never starts. B's gate opens in a finally, so a
        // failed assertion does not leave B (which ignores the token) running behind the test.
        try
        {
            Assert.DoesNotContain(probe.Events, e => e is "end B" or "returned" or "start C");
        }
        finally
        {
            probe.Open("B");
        }

        Assert.True(await endsCancelled);
        string[] events = probe.Events;
        Assert.Contains(events, e => e is "end B");
        Assert.True(Array.IndexOf(events, "end B") < Array.IndexOf(events, "returned"));
        Assert.DoesNotContain(events, e => e is "start C");
    }

    [Fact]
    public async Task A_sibling_that_finishes_after_the_cancellation_does_not_open_a_slot_for_the_next_projectAsync()
    {
        TestRunPlan plan = TestRunPlan.Build([Project("A"), Project("B"), Project("C")], RunRoot);
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Probe probe = new();
        probe.GateOn("A");
        probe.GateOn("B");

        // Both projects ignore the token: the scheduler's first harvest after the cancellation can only be B. The
        // run call returns at the scheduler's first wait, so the scheduler already waits for a slot for C.
        Task<bool> endsCancelled = EndsCancelledNotingAsync(probe, async () => await TestScheduler.RunAsync(
            plan,
            Plain(2),
            async (item, _) => await probe.RunAsync(item, CancellationToken.None),
            [], [], cts.Token));

        await probe.UntilAsync("start B").WaitAsync(TestContext.Current.CancellationToken);
        await cts.CancelAsync();
        probe.Open("B");
        await probe.UntilAsync("end B").WaitAsync(TestContext.Current.CancellationToken);

        // A still runs: the cancellation leaves only after A has finished, and C never starts.
        probe.Open("A");
        Assert.True(await endsCancelled);
        string[] events = probe.Events;
        Assert.True(Array.IndexOf(events, "end A") < Array.IndexOf(events, "returned"));
        Assert.DoesNotContain(events, e => e is "start C");
    }

    [Fact]
    public async Task A_run_alone_project_does_not_start_when_the_run_was_cancelled_while_the_drain_waitedAsync()
    {
        TestRunPlan plan = TestRunPlan.Build([Project("A"), Project("C", runAlone: true)], RunRoot);
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Probe probe = new();
        probe.GateOn("A");

        // A ignores the token and runs while the scheduler drains for the run-alone project C.
        Task<bool> endsCancelled = EndsCancelledNotingAsync(probe, async () => await TestScheduler.RunAsync(
            plan,
            Plain(2),
            async (item, _) => await probe.RunAsync(item, CancellationToken.None),
            [], [], cts.Token));

        await probe.UntilAsync("start A").WaitAsync(TestContext.Current.CancellationToken);
        await cts.CancelAsync();
        probe.Open("A");

        Assert.True(await endsCancelled);
        string[] events = probe.Events;
        Assert.True(Array.IndexOf(events, "end A") < Array.IndexOf(events, "returned"));
        Assert.DoesNotContain(events, e => e is "start C");
    }

    [Fact]
    public async Task A_project_is_not_started_after_the_cancellation_when_a_sibling_finishes_firstAsync()
    {
        TestRunPlan plan = TestRunPlan.Build([Project("A"), Project("B"), Project("C")], RunRoot);
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Probe probe = new();
        probe.GateOn("A");
        probe.GateOn("B");

        // Both projects ignore the token, so B can finish while A still runs and the run is already cancelled: the
        // pool harvests B first and has a free place, but C must not start.
        Task<bool> endsCancelled = EndsWithAsync<OperationCanceledException>(async () => await TestScheduler.RunAsync(
            plan,
            Plain(2),
            async (item, _) => await probe.RunAsync(item, CancellationToken.None),
            [], [], cts.Token));

        await probe.UntilAsync("start B").WaitAsync(TestContext.Current.CancellationToken);
        await cts.CancelAsync();
        probe.Open("B");
        await probe.UntilAsync("end B").WaitAsync(TestContext.Current.CancellationToken);
        await SettleAsync();

        Assert.False(endsCancelled.IsCompleted);
        Assert.DoesNotContain(probe.Events, e => e is "start C");

        probe.Open("A");
        Assert.True(await endsCancelled);
        Assert.DoesNotContain(probe.Events, e => e is "start C");
    }

    [Fact]
    public async Task A_run_alone_project_is_not_started_after_the_cancellation_when_the_pool_drains_normallyAsync()
    {
        TestRunPlan plan = TestRunPlan.Build([Project("A"), Project("Z", runAlone: true)], RunRoot);
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Probe probe = new();
        probe.GateOn("A");

        // A ignores the token and finishes normally after the cancellation; the barrier drains, and Z must not start.
        Task<bool> endsCancelled = EndsWithAsync<OperationCanceledException>(async () => await TestScheduler.RunAsync(
            plan,
            Plain(2),
            async (item, _) => await probe.RunAsync(item, CancellationToken.None),
            [], [], cts.Token));

        await probe.UntilAsync("start A").WaitAsync(TestContext.Current.CancellationToken);
        await cts.CancelAsync();
        probe.Open("A");

        Assert.True(await endsCancelled);
        Assert.DoesNotContain(probe.Events, e => e is "start Z");
    }

    [Fact]
    public async Task A_cancellation_after_the_last_project_started_is_rethrown_when_every_project_finishes_normallyAsync()
    {
        TestRunPlan plan = TestRunPlan.Build([Project("A"), Project("B")], RunRoot);
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Probe probe = new();
        probe.GateOn("A");
        probe.GateOn("B");

        Task<bool> endsCancelled = EndsWithAsync<OperationCanceledException>(async () => await TestScheduler.RunAsync(
            plan,
            Plain(2),
            async (item, _) => await probe.RunAsync(item, CancellationToken.None),
            [], [], cts.Token));

        await probe.UntilAsync("start B").WaitAsync(TestContext.Current.CancellationToken);
        await cts.CancelAsync();
        probe.Open("A");
        probe.Open("B");

        Assert.True(await endsCancelled);
        Assert.Contains(probe.Events, e => e is "end A");
        Assert.Contains(probe.Events, e => e is "end B");
    }

    [Fact]
    public async Task The_merge_follows_the_plan_order_whatever_order_the_projects_finish_inAsync()
    {
        TestRunPlan plan = TestRunPlan.Build([Project("A"), Project("B"), Project("C")], RunRoot);
        Probe probe = new();
        foreach (string name in new[] { "A", "B", "C" })
        {
            probe.GateOn(name);
        }

        List<Finding> findings = [];
        List<ToolProblem> problems = [];
        Task<IReadOnlyList<ProjectRun>> run = TestScheduler.RunAsync(
            plan, Plain(3), async (item, token) => await probe.RunAsync(item, token), findings, problems, TestContext.Current.CancellationToken);

        await probe.UntilAsync("start C").WaitAsync(TestContext.Current.CancellationToken);
        probe.Open("C");
        await probe.UntilAsync("end C").WaitAsync(TestContext.Current.CancellationToken);
        probe.Open("A");
        await probe.UntilAsync("end A").WaitAsync(TestContext.Current.CancellationToken);
        probe.Open("B");

        IReadOnlyList<ProjectRun> runs = await run;
        Assert.Equal(["end C", "end A", "end B"], probe.Events.Where(e => e.StartsWith("end", StringComparison.Ordinal)), StringComparer.Ordinal);
        Assert.Equal(["F-A", "F-B", "F-C"], findings.Select(f => f.RuleId), StringComparer.Ordinal);
        Assert.Equal(["P-A", "P-B", "P-C"], problems.Select(p => p.Id), StringComparer.Ordinal);
        Assert.Equal(["001-A", "002-B", "003-C"], runs.Select(r => Path.GetFileName(r.ResultsDirectory)), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData(null, 1, true)]
    [InlineData("1", 1, true)]
    [InlineData("4", 4, true)]
    [InlineData("0", 1, false)]
    [InlineData("-2", 1, false)]
    [InlineData("many", 1, false)]
    public void Parallelism_parses_like_tiers_and_refuses_anything_but_a_whole_number_of_one_or_more(string? value, int count, bool ok)
    {
        bool parsed = TestParallelism.TryParse(value, out int actual, out string? error);

        Assert.Equal(ok, parsed);
        Assert.Equal(count, actual);
        Assert.Equal(ok, error is null);
        if (ok)
        {
            return;
        }

        Assert.Contains("--parallel", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_large_project_is_not_started_when_the_run_was_cancelled_while_it_waited_for_memoryAsync()
    {
        TestRunPlan plan = TestRunPlan.Build([Project("S"), Project("L", "large")], RunRoot);
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Probe probe = new();
        probe.GateOn("S");

        // The memory is there, but the run is cancelled at the moment the guard reads it: the wait ended on the
        // memory, not on the token, and L must still not start.
        AutoAdvanceClock clock = new();
        TestMemoryGuard guard = new(1, () =>
        {
            cts.Cancel();
            return long.MaxValue;
        }, clock);

        bool cancelled = await EndsWithAsync<OperationCanceledException>(async () => await TestScheduler.RunAsync(
            plan,
            Settings(2, guard),
            async (item, token) => await probe.RunAsync(item, token),
            [], [], cts.Token));

        Assert.True(cancelled);
        Assert.DoesNotContain(probe.Events, e => e is "start L");
    }

    // N12 S1 (M1): the guard carries the clock its wait runs on; the settings carry none.
    [Fact]
    public async Task The_guard_waits_on_its_own_clockAsync()
    {
        AutoAdvanceClock guardClock = new();
        TestRunPlan plan = TestRunPlan.Build([Project("S"), Project("L", "large")], RunRoot);
        using SemaphoreSlim holdS = new(0);

        _ = await TestScheduler.RunAsync(
            plan,
            Settings(2, new TestMemoryGuard(long.MaxValue, () => 0L, guardClock)),
            async (item, token) =>
            {
                if (item.Project.Name is "S")
                {
                    await holdS.WaitAsync(token);
                }
                else
                {
                    _ = holdS.Release();
                }

                return Outcome(item);
            },
            [], [], TestContext.Current.CancellationToken);

        Assert.True(guardClock.Elapsed >= TimeSpan.FromMinutes(5), $"the guard's clock showed {guardClock.Elapsed}");
    }

    // N12 S1 (M3): a memory wait that ends on the run's own cancellation is named as the run's SYT-TIMEOUT, once.
    [Fact]
    public async Task A_memory_wait_cancelled_with_the_run_adds_one_timeout_problem_even_with_two_large_projects_waitingAsync()
    {
        ManualClock clock = new();
        TestRunPlan plan = TestRunPlan.Build([Project("S"), Project("L1", "large"), Project("L2", "large")], RunRoot);
        List<ToolProblem> problems = [];
        List<string> started = [];
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using SemaphoreSlim holdS = new(0);

        Task<bool> ended = EndsWithAsync<OperationCanceledException>(async () => await TestScheduler.RunAsync(
            plan,
            Settings(3, new TestMemoryGuard(long.MaxValue, () => 0L, clock)),
            async (item, token) =>
            {
                lock (started)
                {
                    started.Add(item.Project.Name);
                }

                await holdS.WaitAsync(token);
                return Outcome(item);
            },
            [], problems, cts.Token));
        await SettleAsync();
        Assert.False(ended.IsCompleted);

        await cts.CancelAsync();

        Assert.True(await ended);
        ToolProblem problem = Assert.Single(problems, static p => p.Id is "SYT-TIMEOUT");
        Assert.Contains("memory", problem.Message, StringComparison.Ordinal);
        Assert.Equal(["S"], started);
    }

    [Fact]
    public async Task A_memory_wait_ended_by_the_pools_sibling_cancel_adds_no_timeout_problemAsync()
    {
        ManualClock clock = new();
        TestRunPlan plan = TestRunPlan.Build([Project("S"), Project("L", "large")], RunRoot);
        List<ToolProblem> problems = [];

        Task<bool> ended = EndsWithAsync<InvalidOperationException>(async () => await TestScheduler.RunAsync(
            plan,
            Settings(2, new TestMemoryGuard(long.MaxValue, () => 0L, clock)),
            async (_, token) =>
            {
                // S fails once L is waiting for memory (its delay is the one pending timer): the pool cancels L's wait.
                while (clock.PendingTimers is 0)
                {
                    await Task.Yield();
                }

                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("S failed");
            },
            [], problems, TestContext.Current.CancellationToken));

        Assert.True(await ended);
        Assert.DoesNotContain(problems, static p => p.Id is "SYT-TIMEOUT");
    }

    // N12 S1 follow-up: a cancelled run keeps the findings and problems of the projects that finished, in plan order,
    // and names its cancellation once as the run's own SYT-TIMEOUT.
    [Fact]
    public async Task A_cancelled_run_keeps_the_finished_outcomes_and_reports_one_timeout_for_the_runAsync()
    {
        TestRunPlan plan = TestRunPlan.Build([Project("A"), Project("B"), Project("C")], RunRoot);
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Probe probe = new();
        probe.GateOn("B");
        probe.GateOn("C");
        List<Finding> findings = [];
        List<ToolProblem> problems = [];

        Task<bool> ended = EndsWithAsync<OperationCanceledException>(async () => await TestScheduler.RunAsync(
            plan, Plain(2), async (item, token) => await probe.RunAsync(item, token), findings, problems, cts.Token));

        // A finished, so the pool harvested it when C took its slot; B and C are the two that run.
        await probe.UntilAsync("end A").WaitAsync(TestContext.Current.CancellationToken);
        await probe.UntilAsync("start C").WaitAsync(TestContext.Current.CancellationToken);
        await cts.CancelAsync();

        Assert.True(await ended);
        Assert.Equal(["F-A"], findings.Select(f => f.RuleId), StringComparer.Ordinal);
        Assert.Equal(["P-A", "SYT-TIMEOUT"], problems.Select(p => p.Id), StringComparer.Ordinal);
        Assert.Contains("1 of 3 projects ran", problems[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_cancelled_in_a_memory_wait_after_a_project_finished_keeps_it_and_reports_one_timeoutAsync()
    {
        ManualClock clock = new();
        TestRunPlan plan = TestRunPlan.Build([Project("S"), Project("L1", "large"), Project("L2", "large")], RunRoot);
        List<Finding> findings = [];
        List<ToolProblem> problems = [];
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using SemaphoreSlim holdS = new(0);

        Task<bool> ended = EndsWithAsync<OperationCanceledException>(async () => await TestScheduler.RunAsync(
            plan,
            Settings(3, new TestMemoryGuard(long.MaxValue, () => 0L, clock)),
            async (item, token) =>
            {
                // Only S runs: the large projects wait for memory behind it, and S finishes while they wait.
                await holdS.WaitAsync(token);
                return Outcome(item);
            },
            findings, problems, cts.Token));
        await SettleAsync();
        _ = holdS.Release();
        await SettleAsync();
        Assert.False(ended.IsCompleted);

        await cts.CancelAsync();

        Assert.True(await ended);
        Assert.Equal(["F-S"], findings.Select(f => f.RuleId), StringComparer.Ordinal);
        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, static p => p.Id is "P-S");
        ToolProblem timeout = Assert.Single(problems, static p => p.Id is "SYT-TIMEOUT");
        Assert.Contains("memory", timeout.Message, StringComparison.Ordinal);
    }

    // N12 run-report-cancel: the order of the two rows below is fixed without a timing. B (first in the plan) starts
    // and waits at its gate; A is a large project that starts with B running, so the guard reads the memory for it,
    // and the reading cancels the run (the memory is there, so the wait itself ends normally and adds no problem). A
    // ends on that cancellation before it runs, so its task is done before the scheduler's first harvest over A and
    // B. The scheduler gets there with no wait of its own, so when the run call hands its task back, A is harvested
    // and the pool waits for B alone; only then does the test open B's gate.
    private static TestRunSettings CancelAtTheStartOfA(CancellationTokenSource run)
    {
        return Settings(2, new TestMemoryGuard(1, () =>
        {
            run.Cancel();
            return long.MaxValue;
        }, new AutoAdvanceClock()));
    }

    [Fact]
    public async Task A_sibling_that_fails_after_the_cancellation_was_harvested_answers_the_run_with_its_own_failureAsync()
    {
        TestRunPlan plan = TestRunPlan.Build([Project("B"), Project("A", "large")], RunRoot);
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using SemaphoreSlim holdB = new(0);
        List<string> started = [];
        List<ToolProblem> problems = [];

        // B ignores the token: only its gate ends it, and then it fails with something that is not a cancellation.
        Task<bool> failed = EndsWithAsync<InvalidOperationException>(async () => await TestScheduler.RunAsync(
            plan,
            CancelAtTheStartOfA(cts),
            async (item, _) =>
            {
                started.Add(item.Project.Name);
                await holdB.WaitAsync(CancellationToken.None);
                throw new InvalidOperationException("B failed after the cancellation");
            },
            [], problems, cts.Token));

        Assert.True(cts.IsCancellationRequested);
        Assert.False(failed.IsCompleted);
        _ = holdB.Release();

        // The failure answers the run, not the cancellation (an OperationCanceledException leaves the row as its
        // failure), and a run that failed is not named as cancelled.
        Assert.True(await failed);
        Assert.Equal(["B"], started, StringComparer.Ordinal);
        Assert.DoesNotContain(problems, static p => p.Id is "SYT-TIMEOUT");
    }

    [Fact]
    public async Task A_sibling_that_finishes_during_the_drain_of_a_cancelled_run_keeps_its_outcome_and_counts_as_ranAsync()
    {
        TestRunPlan plan = TestRunPlan.Build([Project("B"), Project("A", "large")], RunRoot);
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Probe probe = new();
        probe.GateOn("B");
        List<Finding> findings = [];
        List<ToolProblem> problems = [];

        // B ignores the token: it runs to completion after A was harvested, with a finding and a problem.
        Task<bool> ended = EndsWithAsync<OperationCanceledException>(async () => await TestScheduler.RunAsync(
            plan,
            CancelAtTheStartOfA(cts),
            async (item, _) => await probe.RunAsync(item, CancellationToken.None),
            findings, problems, cts.Token));

        Assert.True(cts.IsCancellationRequested);
        Assert.False(ended.IsCompleted);
        probe.Open("B");

        Assert.True(await ended);
        Assert.DoesNotContain(probe.Events, e => e is "start A");
        Assert.Equal(["F-B"], findings.Select(f => f.RuleId), StringComparer.Ordinal);
        Assert.Equal(["P-B", "SYT-TIMEOUT"], problems.Select(p => p.Id), StringComparer.Ordinal);
        Assert.Contains("1 of 2 projects ran", problems[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_that_is_not_cancelled_reports_no_timeout_problemAsync()
    {
        TestRunPlan plan = TestRunPlan.Build([Project("A"), Project("B"), Project("C")], RunRoot);
        List<ToolProblem> problems = [];

        _ = await TestScheduler.RunAsync(
            plan, Plain(2), async (item, _) => await Task.FromResult(Outcome(item)), [], problems, TestContext.Current.CancellationToken);

        Assert.Equal(["P-A", "P-B", "P-C"], problems.Select(p => p.Id), StringComparer.Ordinal);
    }
}
