using System.Globalization;

namespace Sy11a.Test.Cli;

// The memory guard of the large tier (#1077): a large-tier project's run is
// heavy, so it does not start while the machine is short of memory. The
// guard reads MemAvailable; when the free memory is under the threshold it
// waits for the memory to come back — but only for a bounded time (R-9):
// after the wait the project starts anyway (fail open), so a short machine
// delays the run instead of hanging it. The small and the medium tier are
// not gated: their runs are light.
internal sealed class TestMemoryGuard
{
    // The threshold of the design: 6 GB of free memory. The wait that
    // follows a short machine is five minutes at most, polled every ten
    // seconds, so the guard never waits unbounded.
    public const long DefaultThresholdBytes = 6L * 1024 * 1024 * 1024;

    public const long BytesPerMegabyte = 1024L * 1024;

    // The floor of a consumer's threshold: below it the guard would
    // never hold a project back (the free memory of a machine is always
    // above half a gigabyte), so the project would run unguarded.
    public const long MinimumThresholdMegabytes = 512;

    // The megabytes a threshold value names: the value that parses as a
    // positive whole number of megabytes, or null when it does not (no
    // value, a value that is not a number, a value that is not positive,
    // a value too large to be a byte count).
    public static long? TryParseMegabytes(string? value)
    {
        bool parsed = long.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long megabytes);

        return parsed && megabytes > 0 && megabytes <= long.MaxValue / BytesPerMegabyte
            ? megabytes
            : null;
    }

    // The bytes of a threshold value in megabytes: null when the value is
    // not a positive whole number of megabytes (the caller refuses such a
    // value, or keeps the default).
    public static long? TryParseThresholdBytes(string? value)
        => TryParseMegabytes(value) is { } megabytes ? megabytes * BytesPerMegabyte : null;

    // The threshold of a consumer's value (Sy11aTestMemoryMb), clamped to
    // [512 MiB, MemTotal]: the bytes the guard waits for. A value below
    // the floor would skip the guard for the project, and a value above
    // the machine's total memory can never be met (the guard waits for
    // free memory), so it would hold the project for the whole wait
    // budget. The clamped value is the one the guard waits for, and the
    // run names it (the value the consumer gave and the value the run
    // used) in its notes.
    public static long ClampedThresholdBytes(long megabytes, long? totalBytes)
    {
        long ceiling = totalBytes is { } total
            ? Math.Max(MinimumThresholdMegabytes, total / BytesPerMegabyte)
            : long.MaxValue;
        long used = Math.Clamp(megabytes, MinimumThresholdMegabytes, ceiling);

        return used > long.MaxValue / BytesPerMegabyte ? long.MaxValue : used * BytesPerMegabyte;
    }

    private const string MemInfoPath = "/proc/meminfo";

    private const string MemAvailableKey = "MemAvailable:";

    private const string MemTotalKey = "MemTotal:";

    private static readonly TimeSpan _maxWait = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan _pollInterval = TimeSpan.FromSeconds(10);

    // The time a started project gets to take its memory before the next
    // guarded start reads the machine again (#1077): a reading taken right
    // after a start still shows the memory the project is about to use.
    private static readonly TimeSpan _settle = TimeSpan.FromSeconds(10);

    private readonly Func<long?> _availableBytes;

    // The clock of the guard: taken once, at the construction, so the wait,
    // the budget and the settle all measure themselves on the same clock.
    private readonly TimeProvider _time;

    // The guarded starts queue behind each other: the tail is the ticket of
    // the last caller in line, and each caller waits for the one before it.
    private Task _tail = Task.CompletedTask;

    // The moment (on the caller's clock) of the last guarded start that
    // rested on a reading; null before the first. Only the ticket holder
    // reads and writes it, and the ticket hand-over orders the holders.
    private long? _lastStart;

    // The clock is the caller's: the wait is a Task.Delay against the
    // TimeProvider the run settings carry, so the wait never runs on a clock
    // the caller cannot see (and a test drives a fake one). The guard takes
    // that clock once, here, instead of once per call: one guard then lives
    // on one clock, so the wait, the budget and the settle cannot disagree
    // about how long the wait was (#1245).
    public TestMemoryGuard(long thresholdBytes, TimeProvider time)
        : this(thresholdBytes, () => ReadAvailableBytes(), time)
    {
    }

    // The probe is the machine's free memory in bytes, or null when it is
    // not known; a test hands in a fake one so the rows do not depend on
    // the host. The clock is the one of the caller (see above).
    public TestMemoryGuard(long thresholdBytes, Func<long?> availableBytes, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(availableBytes);
        ArgumentNullException.ThrowIfNull(time);
        ThresholdBytes = thresholdBytes;
        _availableBytes = availableBytes;
        _time = time;
    }

    public long ThresholdBytes { get; }

    // Waits until the machine has ThresholdBytes free or the wait budget is
    // spent: true when the memory was there, false when the wait ran out
    // (the caller starts the project anyway — fail open). Only the large
    // tier waits; the other tiers start right away. The wait runs against
    // the clock the guard was built with, and the budget is measured on it
    // too, so the two never disagree about how long the wait was.
    //
    // One guarded start at a time (#1077): two large projects that come up
    // together must not both start on one reading. The callers queue; a
    // caller reads the memory only when the one before it has started, and
    // only after that start had a moment to take its memory.
    public async Task<bool> WaitForCapacityAsync(
        string tier,
        CancellationToken cancellationToken,
        long? thresholdBytes = null)
    {
        if (tier is not "large")
        {
            return true;
        }

        TaskCompletionSource mine = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous = Interlocked.Exchange(ref _tail, mine.Task);
        try
        {
            // Not cancellable: the holder before this caller always
            // releases its ticket, and a caller that leaves early must not
            // let its successor overtake a holder still in line.
            await previous.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return await WaitHoldingTicketAsync(thresholdBytes ?? ThresholdBytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ = mine.TrySetResult();
        }
    }

    // A large-tier start that needs no reading (nothing else runs, so the
    // guard does not wait) still stamps its start, so the next guarded
    // start waits for the settle before it reads the memory (#1223). The
    // stamp takes the ticket like a waiter, so it never races the holder.
    public async Task NoteStartAsync(string tier)
    {
        if (tier is not "large")
        {
            return;
        }

        TaskCompletionSource mine = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous = Interlocked.Exchange(ref _tail, mine.Task);
        try
        {
            await previous.ConfigureAwait(false);
            _lastStart = _time.GetTimestamp();
        }
        finally
        {
            _ = mine.TrySetResult();
        }
    }

    private async Task<bool> WaitHoldingTicketAsync(long thresholdBytes, CancellationToken cancellationToken)
    {
        // The previous guarded start gets its settle time before this
        // caller reads the memory. The settle runs on the clock the guard
        // was built with, like every other wait of the guard.
        if (_lastStart is long lastStarted)
        {
            TimeSpan rest = _settle - _time.GetElapsedTime(lastStarted);
            if (rest > TimeSpan.Zero)
            {
                await Task.Delay(rest, _time, cancellationToken).ConfigureAwait(false);
            }
        }

        long started = _time.GetTimestamp();
        while (true)
        {
            long? available = _availableBytes();
            if (available is null)
            {
                return true;
            }

            if (available.Value >= thresholdBytes)
            {
                _lastStart = _time.GetTimestamp();
                return true;
            }

            if (_time.GetElapsedTime(started) >= _maxWait)
            {
                _lastStart = _time.GetTimestamp();
                return false;
            }

            await Task.Delay(_pollInterval, _time, cancellationToken).ConfigureAwait(false);
        }
    }

    // The free memory of the machine, or null when the platform does not
    // say (there is no /proc/meminfo off Linux): an unknown value is a free
    // machine for the guard, so the run never waits for a number it cannot
    // read.
    private static long? ReadAvailableBytes() => ReadMemInfoBytes(MemAvailableKey);

    // The total memory of the machine in bytes, or null when the platform
    // does not say: the ceiling of a clamped consumer threshold (no
    // threshold above the machine's total memory can ever be met).
    public static long? ReadTotalBytes() => ReadMemInfoBytes(MemTotalKey);

    // One value of /proc/meminfo in bytes, or null when the platform does
    // not say it (there is no /proc/meminfo off Linux).
    private static long? ReadMemInfoBytes(string key)
    {
        try
        {
            foreach (string line in File.ReadLines(MemInfoPath))
            {
                if (line.StartsWith(key, StringComparison.Ordinal))
                {
                    return ParseKilobytes(line);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return null;
    }

    // The MemAvailable line in bytes: the kernel reports it in kB
    // ("MemAvailable:   16333860 kB").
    private static long? ParseKilobytes(string line)
    {
        int separator = line.IndexOf(':', StringComparison.Ordinal);
        if (separator < 0)
        {
            return null;
        }

        string[] parts = line[(separator + 1)..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 0
            || !long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long kilobytes))
        {
            return null;
        }

        return kilobytes * 1024;
    }
}
