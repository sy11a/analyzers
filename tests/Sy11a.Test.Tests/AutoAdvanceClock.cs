namespace Sy11a.Test.Tests;

// A clock whose timers fire at once and move the clock forward by the delay they were asked for: a wait of five
// minutes takes no time, and the clock shows how long the wait would have been.
internal sealed class AutoAdvanceClock : TimeProvider
{
    private long _ticks;

    public TimeSpan Elapsed => TimeSpan.FromTicks(Interlocked.Read(ref _ticks));

    // Moves the clock forward by hand (a pair that "took" a while, with no real sleep).
    public void Advance(TimeSpan by) => _ = Interlocked.Add(ref _ticks, by.Ticks);

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _ticks);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (dueTime != Timeout.InfiniteTimeSpan)
        {
            _ = Interlocked.Add(ref _ticks, dueTime.Ticks);
            _ = ThreadPool.QueueUserWorkItem(_ => callback(state));
        }

        return new NoTimer();
    }
}
