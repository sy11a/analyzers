using System.Diagnostics;
using System.Globalization;

namespace Sy11a.Git.ReleasePlease;

// The time the parse of a squash message may take in all, outside the timeout
// of the regular expression of the split: the parser checks it once per body
// line, so a body that is slow to read ends the parse instead of the run.
internal sealed class ParseDeadline
{
    private readonly long _startedAt;
    private readonly TimeSpan _budget;

    public ParseDeadline(TimeSpan budget)
    {
        _startedAt = Stopwatch.GetTimestamp();
        _budget = budget;
    }

    // The time that is left of the budget, never below zero.
    public TimeSpan Remaining
    {
        get
        {
            TimeSpan left = _budget - Stopwatch.GetElapsedTime(_startedAt);
            return left < TimeSpan.Zero ? TimeSpan.Zero : left;
        }
    }

    // Throws when the budget is gone.
    public void ThrowIfExpired()
    {
        if (Remaining > TimeSpan.Zero)
        {
            return;
        }

        throw Expired();
    }

    // The exception that says the budget is gone. A caller whose own timeout
    // the budget shortened throws it unconditionally: its clock and the one of
    // the deadline can disagree by a tick, so it does not ask again.
    internal TimeoutException Expired() =>
        new("the parse used up its time budget of " + _budget.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture) + " s");
}
