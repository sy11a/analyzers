using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The memory guard of the large tier (#1077) with a fake probe and a clock that advances by the waits it is asked
// for: no row reads /proc/meminfo, and none really sleeps.
public sealed class TestMemoryGuardTests
{
    private const long Megabyte = 1024L * 1024;

    private const long Gigabyte = 1024L * 1024 * 1024;

    private static readonly TimeSpan _budget = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan _settle = TimeSpan.FromSeconds(10);

    // A probe that answers from a script (the last answer repeats) and counts its readings.
    private sealed class ScriptedProbe(params long?[] answers)
    {
        private int _readings;

        public int Readings => Volatile.Read(ref _readings);

        public long? Read()
        {
            int at = Interlocked.Increment(ref _readings) - 1;
            return answers[Math.Min(at, answers.Length - 1)];
        }
    }

    private static TestMemoryGuard Guard(ScriptedProbe probe, TimeProvider clock)
        => new(6 * Gigabyte, () => probe.Read(), clock);

    [Theory]
    [InlineData("small")]
    [InlineData("medium")]
    public async Task The_small_and_the_medium_tier_start_at_once_without_reading_the_memoryAsync(string tier)
    {
        ScriptedProbe probe = new(Gigabyte);
        AutoAdvanceClock clock = new();

        bool started = await Guard(probe, clock).WaitForCapacityAsync(tier, TestContext.Current.CancellationToken);

        Assert.True(started);
        Assert.Equal(0, probe.Readings);
        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
    }

    [Fact]
    public async Task A_large_project_starts_at_once_when_the_memory_is_thereAsync()
    {
        ScriptedProbe probe = new(8 * Gigabyte);
        AutoAdvanceClock clock = new();

        bool started = await Guard(probe, clock).WaitForCapacityAsync("large", TestContext.Current.CancellationToken);

        Assert.True(started);
        Assert.Equal(1, probe.Readings);
        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
    }

    [Fact]
    public async Task An_unknown_reading_is_a_free_machineAsync()
    {
        ScriptedProbe probe = new((long?)null);
        AutoAdvanceClock clock = new();

        bool started = await Guard(probe, clock).WaitForCapacityAsync("large", TestContext.Current.CancellationToken);

        Assert.True(started);
        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
    }

    [Fact]
    public async Task A_short_machine_is_polled_until_the_memory_comes_backAsync()
    {
        ScriptedProbe probe = new(2 * Gigabyte, 2 * Gigabyte, 8 * Gigabyte);
        AutoAdvanceClock clock = new();

        bool started = await Guard(probe, clock).WaitForCapacityAsync("large", TestContext.Current.CancellationToken);

        Assert.True(started);
        Assert.Equal(3, probe.Readings);
        Assert.Equal(TimeSpan.FromSeconds(20), clock.Elapsed);
    }

    [Fact]
    public async Task A_machine_that_stays_short_is_waited_for_a_bounded_time_then_the_start_fails_openAsync()
    {
        ScriptedProbe probe = new(Gigabyte);
        AutoAdvanceClock clock = new();

        bool started = await Guard(probe, clock).WaitForCapacityAsync("large", TestContext.Current.CancellationToken);

        Assert.False(started);
        Assert.True(clock.Elapsed >= _budget, $"the wait ended after {clock.Elapsed}");
        Assert.True(clock.Elapsed < _budget + _settle, $"the wait was not bounded: {clock.Elapsed}");
    }

    [Fact]
    public async Task A_second_start_reads_the_memory_only_after_the_settle_time_of_the_first_oneAsync()
    {
        ScriptedProbe probe = new(8 * Gigabyte);
        AutoAdvanceClock clock = new();
        TestMemoryGuard guard = Guard(probe, clock);

        _ = await guard.WaitForCapacityAsync("large", TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
        _ = await guard.WaitForCapacityAsync("large", TestContext.Current.CancellationToken);

        Assert.Equal(_settle, clock.Elapsed);
        Assert.Equal(2, probe.Readings);
    }

    // ---- the per-project threshold (#1284): the call's threshold replaces the guard's ----

    [Fact]
    public async Task A_large_project_with_a_2_GB_threshold_starts_at_once_on_3_GB_freeAsync()
    {
        ScriptedProbe probe = new(3 * Gigabyte);
        AutoAdvanceClock clock = new();

        bool started = await Guard(probe, clock).WaitForCapacityAsync("large", TestContext.Current.CancellationToken, 2 * Gigabyte);

        Assert.True(started);
        Assert.Equal(1, probe.Readings);
        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
    }

    // The same machine without a project threshold: the guard's 6 GB holds the start for the bounded wait.
    [Fact]
    public async Task Without_a_project_threshold_the_6_GB_default_holds_the_start_on_3_GB_freeAsync()
    {
        ScriptedProbe probe = new(3 * Gigabyte);
        AutoAdvanceClock clock = new();

        bool started = await Guard(probe, clock).WaitForCapacityAsync("large", TestContext.Current.CancellationToken);

        Assert.False(started);
        Assert.True(clock.Elapsed >= _budget, $"the wait ended after {clock.Elapsed}");
    }

    [Fact]
    public async Task A_2_GB_project_is_polled_until_2_GB_are_freeAsync()
    {
        ScriptedProbe probe = new(Gigabyte, Gigabyte, 2 * Gigabyte);
        AutoAdvanceClock clock = new();

        bool started = await Guard(probe, clock).WaitForCapacityAsync("large", TestContext.Current.CancellationToken, 2 * Gigabyte);

        Assert.True(started);
        Assert.Equal(3, probe.Readings);
        Assert.Equal(TimeSpan.FromSeconds(20), clock.Elapsed);
    }

    // The bounded wait and the fail-open start are unchanged under a project threshold.
    [Fact]
    public async Task A_2_GB_project_on_a_machine_that_stays_short_is_waited_for_a_bounded_time_then_fails_openAsync()
    {
        ScriptedProbe probe = new(Gigabyte);
        AutoAdvanceClock clock = new();

        bool started = await Guard(probe, clock).WaitForCapacityAsync("large", TestContext.Current.CancellationToken, 2 * Gigabyte);

        Assert.False(started);
        Assert.True(clock.Elapsed >= _budget, $"the wait ended after {clock.Elapsed}");
        Assert.True(clock.Elapsed < _budget + _settle, $"the wait was not bounded: {clock.Elapsed}");
    }

    [Fact]
    public async Task A_project_threshold_does_not_gate_the_small_tierAsync()
    {
        ScriptedProbe probe = new(0L);
        AutoAdvanceClock clock = new();

        bool started = await Guard(probe, clock).WaitForCapacityAsync("small", TestContext.Current.CancellationToken, long.MaxValue);

        Assert.True(started);
        Assert.Equal(0, probe.Readings);
    }

    // Sy11aTestMemoryMb as the project records it: a positive whole number of megabytes; anything else is no value.
    [Theory]
    [InlineData("2048", 2048L)]
    [InlineData(" 2048 ", 2048L)]
    [InlineData("1", 1L)]
    [InlineData("3584", 3584L)]
    public void A_positive_megabyte_count_is_the_threshold(string value, long megabytes)
    {
        Assert.Equal(megabytes, TestMemoryGuard.TryParseMegabytes(value));
        Assert.Equal(megabytes * Megabyte, TestMemoryGuard.TryParseThresholdBytes(value));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("-2048")]
    [InlineData("abc")]
    [InlineData("2048MB")]
    [InlineData("2048.5")]
    [InlineData("0x800")]
    [InlineData("9223372036854775807")]
    [InlineData("99999999999999999999")]
    public void An_absent_or_invalid_value_parses_to_no_threshold(string? value)
    {
        Assert.Null(TestMemoryGuard.TryParseMegabytes(value));
        Assert.Null(TestMemoryGuard.TryParseThresholdBytes(value));
    }

    // Minor 6 (#1284 review): a consumer's Sy11aTestMemoryMb is clamped to [512 MiB, MemTotal]. A value below the floor
    // would leave the project unguarded, a value above the machine's total memory could never be met.
    [Theory]
    [InlineData(1L, 512L)]
    [InlineData(100L, 512L)]
    [InlineData(511L, 512L)]
    [InlineData(512L, 512L)]
    [InlineData(2048L, 2048L)]
    [InlineData(16384L, 16384L)]
    [InlineData(16385L, 16384L)]
    [InlineData(99999999L, 16384L)]
    public void The_threshold_is_clamped_to_the_floor_and_the_total_memory(long megabytes, long usedMegabytes)
        => Assert.Equal(usedMegabytes * Megabyte, TestMemoryGuard.ClampedThresholdBytes(megabytes, 16 * Gigabyte));

    // A machine whose total memory is below the floor still keeps the floor: the floor wins over the ceiling.
    [Fact]
    public void A_total_memory_below_the_floor_keeps_the_floor()
        => Assert.Equal(512 * Megabyte, TestMemoryGuard.ClampedThresholdBytes(2048, 256 * Megabyte));

    // An unknown total memory (no /proc/meminfo) bounds the value by the floor only.
    [Theory]
    [InlineData(100L, 512L)]
    [InlineData(2048L, 2048L)]
    [InlineData(99999999L, 99999999L)]
    public void An_unknown_total_memory_clamps_to_the_floor_only(long megabytes, long usedMegabytes)
        => Assert.Equal(usedMegabytes * Megabyte, TestMemoryGuard.ClampedThresholdBytes(megabytes, totalBytes: null));

    [Fact]
    public void A_value_too_large_for_a_byte_count_is_the_largest_byte_count()
        => Assert.Equal(long.MaxValue, TestMemoryGuard.ClampedThresholdBytes(long.MaxValue, totalBytes: null));

    private const int YieldBound = 2_000_000;

    // Lets the thread pool run until the condition holds. The bound only makes a broken row fail instead of hang.
    private static async Task UntilAsync(Func<bool> condition)
    {
        for (int i = 0; !condition(); i++)
        {
            Assert.True(i < YieldBound, "the guard did not reach the expected state");
            await Task.Yield();
        }
    }

    // Lets the pending continuations run, so a row that expects nothing to happen has given it the chance.
    private static async Task QuietAsync()
    {
        for (int i = 0; i < 2000; i++)
        {
            await Task.Yield();
        }
    }

    // A probe whose answer the row switches: a short machine (2 GB) until it frees the memory.
    private sealed class SwitchProbe
    {
        private int _readings;

        private long _answer = 2 * Gigabyte;

        public int Readings => Volatile.Read(ref _readings);

        public void Free() => Volatile.Write(ref _answer, 8 * Gigabyte);

        public long? Read()
        {
            _ = Interlocked.Increment(ref _readings);
            return Volatile.Read(ref _answer);
        }
    }

    [Fact]
    public async Task A_second_caller_reads_the_memory_only_after_the_first_has_started_and_settledAsync()
    {
        SwitchProbe probe = new();
        ManualClock clock = new();
        TestMemoryGuard guard = new(6 * Gigabyte, () => probe.Read(), clock);
        CancellationToken token = TestContext.Current.CancellationToken;

        // Caller 1 reads a short machine and waits for the memory to come back.
        Task<bool> first = guard.WaitForCapacityAsync("large", token);
        await UntilAsync(() => clock.PendingTimers is 1);
        Assert.Equal(1, probe.Readings);

        // Caller 2 joins while caller 1 is mid-wait: it queues and takes no reading.
        Task<bool> second = guard.WaitForCapacityAsync("large", token);
        await QuietAsync();
        Assert.False(second.IsCompleted);
        Assert.Equal(1, probe.Readings);

        // The memory comes back: caller 1 starts at once. Caller 2 gets its turn but waits out the settle.
        probe.Free();
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await first);
        TimeSpan firstStart = clock.Elapsed;
        await UntilAsync(() => clock.PendingTimers is 1);
        Assert.False(second.IsCompleted);
        Assert.Equal(2, probe.Readings);

        clock.Advance(_settle - TimeSpan.FromMilliseconds(1));
        await QuietAsync();
        Assert.False(second.IsCompleted);
        Assert.Equal(2, probe.Readings);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(await second);
        Assert.Equal(3, probe.Readings);
        Assert.Equal(firstStart + _settle, clock.Elapsed);
    }

    [Fact]
    public async Task A_waiter_cancelled_while_queued_releases_its_place_after_the_holder_and_the_next_one_proceedsAsync()
    {
        SwitchProbe probe = new();
        ManualClock clock = new();
        TestMemoryGuard guard = new(6 * Gigabyte, () => probe.Read(), clock);
        CancellationToken token = TestContext.Current.CancellationToken;
        using CancellationTokenSource leaving = new();

        Task<bool> holder = guard.WaitForCapacityAsync("large", token);
        await UntilAsync(() => clock.PendingTimers is 1);
        Task<bool> cancelled = guard.WaitForCapacityAsync("large", leaving.Token);
        Task<bool> next = guard.WaitForCapacityAsync("large", token);

        await leaving.CancelAsync();
        await QuietAsync();

        // The cancelled waiter does not leave before the holder, so the one behind it cannot overtake.
        Assert.False(cancelled.IsCompleted);
        Assert.False(next.IsCompleted);
        Assert.Equal(1, probe.Readings);

        probe.Free();
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await holder);
        await UntilAsync(() => cancelled.IsCompleted);
        Assert.True(cancelled.IsCanceled);

        // The cancelled waiter took no reading; the next one settles after the holder's start and starts.
        await UntilAsync(() => clock.PendingTimers is 1);
        Assert.False(next.IsCompleted);
        clock.Advance(_settle);
        Assert.True(await next);
        Assert.Equal(3, probe.Readings);
    }

    [Fact]
    public async Task A_holder_cancelled_mid_poll_releases_the_place_to_the_next_callerAsync()
    {
        SwitchProbe probe = new();
        ManualClock clock = new();
        TestMemoryGuard guard = new(6 * Gigabyte, () => probe.Read(), clock);
        CancellationToken token = TestContext.Current.CancellationToken;
        using CancellationTokenSource leaving = new();

        Task<bool> holder = guard.WaitForCapacityAsync("large", leaving.Token);
        await UntilAsync(() => clock.PendingTimers is 1);
        Task<bool> next = guard.WaitForCapacityAsync("large", token);

        probe.Free();
        await leaving.CancelAsync();

        await UntilAsync(() => holder.IsCompleted && next.IsCompleted);
        Assert.True(holder.IsCanceled);
        Assert.True(next.IsCompletedSuccessfully);
        Assert.True(await next);
    }

    [Fact]
    public async Task A_cancelled_wait_leaves_with_the_cancellation_and_does_not_block_the_next_callerAsync()
    {
        ScriptedProbe probe = new(8 * Gigabyte);
        AutoAdvanceClock clock = new();
        TestMemoryGuard guard = Guard(probe, clock);
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await guard.WaitForCapacityAsync("large", cts.Token));
        bool started = await guard.WaitForCapacityAsync("large", TestContext.Current.CancellationToken);

        Assert.True(started);
    }

    // N12 S1 (M1): the guard takes its clock once, at the construction.
    [Fact]
    public void A_guard_without_a_clock_is_refused()
        => Assert.Throws<ArgumentNullException>(() => new TestMemoryGuard(6 * Gigabyte, () => 8 * Gigabyte, null!));

    [Fact]
    public async Task A_start_noted_on_the_guard_settles_the_next_wait_on_the_clock_of_the_guardAsync()
    {
        ScriptedProbe probe = new(8 * Gigabyte);
        AutoAdvanceClock clock = new();
        TestMemoryGuard guard = Guard(probe, clock);

        await guard.NoteStartAsync("large");
        clock.Advance(TimeSpan.FromSeconds(3));
        _ = await guard.WaitForCapacityAsync("large", TestContext.Current.CancellationToken);

        // 3 seconds passed since the start; the settle is 10, so the wait spends the remaining 7 on the guard's clock.
        Assert.Equal(TimeSpan.FromSeconds(10), clock.Elapsed);
    }

    [Fact]
    public async Task A_small_start_noted_on_the_guard_does_not_stamp_the_settleAsync()
    {
        ScriptedProbe probe = new(8 * Gigabyte);
        AutoAdvanceClock clock = new();
        TestMemoryGuard guard = Guard(probe, clock);

        await guard.NoteStartAsync("small");
        _ = await guard.WaitForCapacityAsync("large", TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
    }

    [Fact]
    public async Task A_guard_built_on_one_clock_is_unmoved_by_another_clock_that_runs_besideAsync()
    {
        AutoAdvanceClock guardClock = new();
        AutoAdvanceClock other = new();
        TestMemoryGuard guard = Guard(new ScriptedProbe(2 * Gigabyte, 2 * Gigabyte, 8 * Gigabyte), guardClock);

        other.Advance(TimeSpan.FromHours(1));
        _ = await guard.WaitForCapacityAsync("large", TestContext.Current.CancellationToken);

        Assert.True(guardClock.Elapsed > TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromHours(1), other.Elapsed);
    }
}
