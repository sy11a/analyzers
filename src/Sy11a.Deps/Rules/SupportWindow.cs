using System.Globalization;

namespace Sy11a.Deps.Rules;

// The end-of-support window the host rules and the framework rules
// share (plan ruling "End-of-support advisories"): the window SYV0021
// judges the platform's channels by and SYV0022 the repositories'
// frameworks by — one judgement, so the two rules window and word the
// same date the same way. Silence outside the window: a channel the
// metadata carries no date for, or one whose date sits further out
// than the horizon.
internal static class SupportWindow
{
    // How far before its end-of-support date a channel is still
    // listed as an advisory signal — SYV0021's window, shared (plan
    // ruling "End-of-support advisories").
    private const int HorizonDays = 90;

    // The window today sits in for one channel's end-of-support date:
    // null is silence — the channel carries no date, or its date sits
    // further out than the horizon — and a signal otherwise, saying
    // whether the date has passed and how many days are left of it.
    internal static Signal? Of(DateOnly? endOfSupport, DateOnly today)
    {
        if (endOfSupport is not { } eos)
        {
            return null;
        }

        int daysLeft = eos.DayNumber - today.DayNumber;
        return daysLeft > HorizonDays ? null : new Signal(daysLeft <= 0, daysLeft, eos);
    }

    // The message of a finding the window raised, on the subject the
    // caller names — the host's own component or the repository's own
    // project: the error names the date the channel reached, the
    // advisory the date it reaches and the days left of it.
    internal static string Message(string subject, Signal signal)
    {
        return signal.Past
            ? $"{subject} reached end of support on {Date(signal.Date)}"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{subject} reaches end of support on {Date(signal.Date)}, {signal.DaysLeft} days left");
    }

    // One date as the messages state it: `yyyy-MM-dd`, invariant — the
    // same shape the metadata's own dates wear.
    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // One end-of-support date today sits inside: whether the date has
    // passed, the days left of it — zero on the date itself, negative
    // once past — and the date itself. A record, because the signal
    // is data with value equality.
    internal sealed record Signal(bool Past, int DaysLeft, DateOnly Date);
}
