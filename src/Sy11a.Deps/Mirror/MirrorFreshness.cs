using System.Globalization;

namespace Sy11a.Deps.Mirror;

// Whether the mirror may be read at all (case 0011 R-022): every source
// the gate reads must be there, must vouch for its data and must not be
// older than `MaxAge`. The verdict is one message per problem,
// `<source id>: <what>`, and only an empty list lets the rules read on —
// the gate fails closed, it never falls back to a live API. A fetch time
// in the future reads as unreadable, not as very fresh: a clock that
// went back must not make an old copy pass.
internal static class MirrorFreshness
{
    // The age a mirrored source may have: two days, the cadence the
    // advisories themselves keep.
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(48);

    // How far after now a fetch time may lie before it is unreadable: the
    // store writes the mirror's own clock, and a small skew between hosts
    // is not a problem — a large one is.
    private static readonly TimeSpan _futureSlack = TimeSpan.FromMinutes(5);

    // Every problem of the mirror, in the walk's read order: the
    // release index, the channels it lists, the KEV feed — `MirrorWalk`
    // is the walk itself (R-022), and each source it visits is judged
    // here; the index's own anomalies — no channels listed, a channel
    // entry the catalogue refuses — are its problems too.
    public static IReadOnlyList<string> Problems(MirrorStore store, DateTimeOffset now)
    {
        List<string> problems = [];
        MirrorWalk.Sources(
            store,
            (source, read) => problems.AddRange(ProblemFor(source, read, now)),
            text => problems.Add(text));
        return problems;
    }

    // One source's verdict: missing, unreadable, or present and maybe too
    // old. An empty list is the one source that is no problem at all; an
    // unknown verdict is never fresh.
    private static IReadOnlyList<string> ProblemFor(MirrorSource source, MirrorRead read, DateTimeOffset now)
    {
        return read switch
        {
            MirrorRead.Missing => [$"{source.Id}: missing"],
            MirrorRead.Unreadable unreadable => [$"{source.Id}: unreadable: {unreadable.Reason}"],
            MirrorRead.Present present => AgeProblems(source, present.Sidecar.FetchedAt, now),
            _ => [$"{source.Id}: unreadable: unknown state"],
        };
    }

    // The age of a present source as a verdict of its own.
    private static IReadOnlyList<string> AgeProblems(MirrorSource source, DateTimeOffset fetchedAt, DateTimeOffset now)
    {
        string? problem = AgeProblem(source, fetchedAt, now);
        return problem is null ? [] : [problem];
    }

    // Unreadable when the sidecar's clock sits in the future, too old when
    // it sits further back than `MaxAge`.
    private static string? AgeProblem(MirrorSource source, DateTimeOffset fetchedAt, DateTimeOffset now)
    {
        if (fetchedAt - now > _futureSlack)
        {
            return $"{source.Id}: unreadable: the fetch time is more than 5 minutes after now (fetched {Iso(fetchedAt)})";
        }

        TimeSpan age = now - fetchedAt;
        if (age <= MaxAge)
        {
            return null;
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{source.Id}: older than 48 hours (fetched {Iso(fetchedAt)}, age {(long)Math.Ceiling(age.TotalHours)} hours)");
    }

    // The round-trip form, the one the sidecar writes and every report
    // reads back.
    private static string Iso(DateTimeOffset time) => time.ToString("O", CultureInfo.InvariantCulture);
}
