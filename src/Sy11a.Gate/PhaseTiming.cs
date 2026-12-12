using System.Diagnostics;
using System.Globalization;

namespace Sy11a.Gate;

// #1368 C8: the wall time of one phase of a check run (the lint's probes,
// graph read, sandbox decision, restore, closure gate, build, signature verifies
// and analysis; the test tool's restore, graph read, build and test run; the
// arch's workspace load, coupling log, rule passes, clones and report
// sections), written as one `phase: <name> <seconds>s` line to stderr when the
// phase ends - whether it returned or threw, so a failing run still shows where
// its time went. Phases may nest (the lint's analysis includes its verifies),
// and a phase that runs twice (a retry, a second graph read) writes two lines.
//
// Report only, and opt-in: the lines are written only when the environment
// variable SY11A_PHASE_TIMINGS is "1" (or to a writer the caller names), so a
// default run's stderr, its SARIF, JSON and Markdown are what they were. The
// phases sit in library code the tests call in parallel; a default-on line
// on the process-wide Console.Error would land in another test's captured
// stderr. A line that cannot be written (a closed stderr) is dropped: the
// timing never changes the run.
public static class PhaseTiming
{
    // The switch that turns the lines on for a run.
    public const string SwitchVariable = "SY11A_PHASE_TIMINGS";

    // Times an asynchronous phase and writes its line to `error`, or to
    // Console.Error when none is named and the switch is on.
    public static async Task<T> TimeAsync<T>(string phase, Func<Task<T>> work, TextWriter? error = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        TextWriter? writer = WriterFor(error);
        long start = Stopwatch.GetTimestamp();
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            await WriteAsync(writer, phase, start).ConfigureAwait(false);
        }
    }

    // Times an asynchronous phase with no result, like TimeAsync<T>.
    public static async Task TimeAsync(string phase, Func<Task> work, TextWriter? error = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        TextWriter? writer = WriterFor(error);
        long start = Stopwatch.GetTimestamp();
        try
        {
            await work().ConfigureAwait(false);
        }
        finally
        {
            await WriteAsync(writer, phase, start).ConfigureAwait(false);
        }
    }

    // Times a synchronous phase, like TimeAsync<T>.
    public static T Time<T>(string phase, Func<T> work, TextWriter? error = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        TextWriter? writer = WriterFor(error);
        long start = Stopwatch.GetTimestamp();
        try
        {
            return work();
        }
        finally
        {
            Write(writer, phase, start);
        }
    }

    // Times a synchronous phase with no result, like Time<T>.
    public static void Time(string phase, Action work, TextWriter? error = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        _ = Time(
            phase,
            () =>
            {
                work();
                return true;
            },
            error);
    }

    // The line itself: the phase name and the seconds with two decimals, in the
    // invariant culture so the line reads the same on every machine.
    public static string Line(string phase, TimeSpan elapsed)
        => string.Create(CultureInfo.InvariantCulture, $"phase: {phase} {elapsed.TotalSeconds:0.00}s");

    // The writer of a phase: the one the caller names, else Console.Error when
    // the switch is on, else none.
    private static TextWriter? WriterFor(TextWriter? error)
        => error ?? (SwitchedOn() ? Console.Error : null);

    private static bool SwitchedOn()
        => string.Equals(Environment.GetEnvironmentVariable(SwitchVariable), "1", StringComparison.Ordinal);

    private static async Task WriteAsync(TextWriter? writer, string phase, long start)
    {
        if (writer is null)
        {
            return;
        }

        try
        {
            await writer.WriteLineAsync(Line(phase, Stopwatch.GetElapsedTime(start)), CancellationToken.None).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // A closed stderr drops the line; the run goes on.
        }
        catch (ObjectDisposedException)
        {
            // A disposed writer drops the line; the run goes on.
        }
    }

    private static void Write(TextWriter? writer, string phase, long start)
    {
        if (writer is null)
        {
            return;
        }

        try
        {
            writer.WriteLine(Line(phase, Stopwatch.GetElapsedTime(start)));
        }
        catch (IOException)
        {
            // A closed stderr drops the line; the run goes on.
        }
        catch (ObjectDisposedException)
        {
            // A disposed writer drops the line; the run goes on.
        }
    }
}
