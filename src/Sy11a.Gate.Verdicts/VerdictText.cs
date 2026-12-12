using System.Globalization;

namespace Sy11a.Gate.Verdicts;

// The user-visible text formats shared between the lint and arch
// profile reports (case 0006 R-080 / R-081). Both tools produce the
// same `yyyy-MM-dd` date and the same `gone`/`changed` state strings
// so a profile run from either tool renders byte-identical accepted
// and expired-verdict sections for the same operator verdict entry.
public static class VerdictText
{
    // The verdict's approval date in `yyyy-MM-dd`, invariant culture:
    // the same shape `VerdictFile.Parse` accepts on the way in, so an
    // operator can read an approved date in the report, copy it, and
    // paste it back into `verdicts.proposed.yaml` without reformatting.
    public static string Approved(DateOnly approved)
        => approved.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // The verdict state as written to `ProfileExpiredVerdict.State`
    // (case 0006 R-081): `Gone` -> "gone", `Changed` -> "changed",
    // `WarnsInProfileMode` -> "rule warns in profile mode" (#512 item 4). An
    // unexpected state (including `Valid`, which the matcher filters
    // out before this is called) raises `ArgumentOutOfRangeException`
    // - the type does not silently fall through to `ToString()` and
    // emit an enum-spelling string the JSON reader cannot parse back.
    public static string State(VerdictState state)
    {
        return state switch
        {
            VerdictState.Gone => "gone",
            VerdictState.Changed => "changed",
            VerdictState.WarnsInProfileMode => "rule warns in profile mode",
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, "no text for this verdict state"),
        };
    }
}
