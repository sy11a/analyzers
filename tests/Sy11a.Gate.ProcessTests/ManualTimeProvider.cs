namespace Sy11a.Gate.ProcessTests;

// A hand-written clock for small tests (R-023): no timer fires until the test calls `FireAll`. `DueTimes` lists the
// timers created so far, so a test can act while the code under test waits on one.
internal sealed class ManualTimeProvider : TimeProvider
{
    private static readonly DateTimeOffset _start = new(2026, 10, 16, 0, 0, 0, TimeSpan.Zero);

    private readonly Lock _gate = new();

    private readonly List<ManualTimer> _timers = [];

    private TimeSpan _elapsed;

    public IReadOnlyList<TimeSpan> DueTimes
    {
        get
        {
            lock (_gate)
            {
                return [.. _timers.Select(static t => t.DueTime)];
            }
        }
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _start + _elapsed;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ManualTimer timer = new(callback, state, dueTime);
        lock (_gate)
        {
            _timers.Add(timer);
        }

        return timer;
    }

    // Moves the clock past every pending timer and fires those not disposed.
    public void FireAll()
    {
        List<ManualTimer> due;
        lock (_gate)
        {
            due = [.. _timers];
            foreach (ManualTimer timer in due)
            {
                if (timer.DueTime > _elapsed)
                {
                    _elapsed = timer.DueTime;
                }
            }
        }

        foreach (ManualTimer timer in due)
        {
            timer.Fire();
        }
    }

    private sealed class ManualTimer(TimerCallback callback, object? state, TimeSpan dueTime) : ITimer
    {
        private bool _disposed;

        public TimeSpan DueTime { get; private set; } = dueTime;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            DueTime = dueTime;
            return !_disposed;
        }

        public void Fire()
        {
            if (_disposed)
            {
                return;
            }

            callback(state);
        }

        public void Dispose() => _disposed = true;

        public ValueTask DisposeAsync()
        {
            _disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
