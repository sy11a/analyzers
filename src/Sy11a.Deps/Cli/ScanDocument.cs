using System.Globalization;
using System.Text.Json;
using Sy11a.Deps.Mirror;
using Sy11a.Gate;

namespace Sy11a.Deps.Cli;

// The document `scan` writes (case 0011 R-063, plan ruling "`scan`'s
// document"): one JSON object of the schema version, the run time, the
// host root, the mirror sources with their ages, the refs the scan
// read, the lines naming what it did not check, and the findings,
// sorted by key so the document diffs. The key grammar: `host#<channel>#<kind>#<version>`
// for the platform, `<repo remote>#<rule>#<project path>#<channel>` for a
// repository's SYV0022 and `<repo remote>#<error id>#-` for a
// repository whose read refused — packages join in M5 as
// `<repo remote>#<advisory id>#<package>`. The refs and the
// not-checked lines are the amendment of 2026-10-28 (R-063 as
// amended, PR #1020): what the walk did not read is visible in the
// document. This is the fleet's report, not a run's: it writes no
// SARIF, and clerk reads it (V15).
internal static class ScanDocument
{
    // The sources of the document from the mirror the run read: the
    // release index, every channel it lists, and the KEV feed — the
    // same enumeration the freshness check walks (R-022, `MirrorWalk`
    // is the walk), answered here as data. The freshness check has
    // passed when this runs, so a source that reads with a problem is
    // a pair that changed under the run; it carries the problem's
    // text, never a missing entry.
    public static IReadOnlyList<ScanMirrorSource> SourcesOf(MirrorOptions mirror, DateTimeOffset now)
    {
        MirrorStore store = new(mirror.Directory);
        List<ScanMirrorSource> sources = [];
        MirrorWalk.Sources(store, (source, read) => sources.Add(SourceOf(source, read, now)));
        return sources;
    }

    // One source's entry: present with its fetch time and its age, the
    // age in whole hours rounded up — the shape the freshness problem
    // names it by — and any other read as the problem's own text.
    private static ScanMirrorSource SourceOf(MirrorSource source, MirrorRead read, DateTimeOffset now)
    {
        return read switch
        {
            MirrorRead.Present present => new ScanMirrorSource(source.Id, present.Sidecar.FetchedAt, AgeHours(present.Sidecar.FetchedAt, now), Problem: null),
            MirrorRead.Missing => new ScanMirrorSource(source.Id, FetchedAt: null, AgeHours: null, Problem: $"{source.Id}: missing"),
            MirrorRead.Unreadable unreadable => new ScanMirrorSource(source.Id, FetchedAt: null, AgeHours: null, Problem: $"{source.Id}: unreadable: {unreadable.Reason}"),
            _ => new ScanMirrorSource(source.Id, FetchedAt: null, AgeHours: null, Problem: $"{source.Id}: unreadable: unknown state"),
        };
    }

    // The age of a fetch time in whole hours, rounded up: an hour and
    // a minute old is two hours old — the side the refusal of R-022
    // rounds to. A fetch time in the future reads as no age at all:
    // the freshness check owns that judgement.
    private static long? AgeHours(DateTimeOffset fetchedAt, DateTimeOffset now)
    {
        if (now < fetchedAt)
        {
            return 0;
        }

        return (long)Math.Ceiling((now - fetchedAt).TotalHours);
    }

    // The document as bytes: built once, written whole. The findings
    // are sorted by key, ordinal, so two runs of the same tree answer
    // byte-equal documents — the document diffs. The refs and the
    // not-checked lines keep the order the run made them in: the walk's
    // own order, then each repository's remote-id lines, then the host's.
    public static byte[] Build(
        DateTimeOffset runTime,
        string hostRoot,
        IReadOnlyList<ScanMirrorSource> sources,
        IReadOnlyList<ScanRef> refs,
        IReadOnlyList<string> notChecked,
        IReadOnlyList<ScanFinding> findings)
    {
        using MemoryStream buffer = new();
        using Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { Indented = true, MaxDepth = MirrorSources.MaxJsonDepth });
        writer.WriteStartObject();
        writer.WriteNumber("schemaVersion", 1);
        writer.WriteString("runTime", Iso(runTime));
        writer.WriteString("hostRoot", hostRoot);

        writer.WriteStartArray("sources");
        foreach (ScanMirrorSource source in sources)
        {
            writer.WriteStartObject();
            writer.WriteString("name", source.Name);
            if (source.Problem is { } problem)
            {
                writer.WriteString("problem", problem);
            }
            else
            {
                writer.WriteString("fetchedAt", Iso(source.FetchedAt ?? runTime));
                writer.WriteNumber("ageHours", source.AgeHours ?? 0);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        WriteRefs(writer, refs);
        WriteNotChecked(writer, notChecked);

        List<ScanFinding> sorted = [.. findings];
        sorted.Sort(static (left, right) => string.CompareOrdinal(left.Key, right.Key));
        writer.WriteStartArray("findings");
        foreach (ScanFinding finding in sorted)
        {
            WriteFinding(writer, finding);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
        return buffer.ToArray();
    }

    // The refs of the scanned remotes (R-063 as amended, PR #1020): the
    // remote, the local tracking ref that was read, and the two object
    // ids — the one the local ref resolved to and the one the remote's
    // own answer named. Every member is always there, and its null
    // says what is unknown: the remote's id is null when the remote
    // did not answer, the ref and the local id when the ref would not
    // resolve at all.
    private static void WriteRefs(Utf8JsonWriter writer, IReadOnlyList<ScanRef> refs)
        => JsonMembers.WriteObjects(writer, "refs", refs, static (w, reference) => WriteRef(w, reference));

    // The members of one scanned remote's ref, under the null contract
    // the `refs` comment above states: each member's null says what is
    // unknown about that remote.
    private static void WriteRef(Utf8JsonWriter writer, ScanRef reference)
    {
        writer.WriteString("remote", reference.Remote);
        writer.WriteString("ref", reference.Ref);
        writer.WriteString("localObjectId", reference.LocalObjectId);
        writer.WriteString("remoteObjectId", reference.RemoteObjectId);
    }

    // The lines naming what the walk and the reads did not check (R-063
    // as amended, PR #1020): one string per thing, in the order the run
    // found it.
    private static void WriteNotChecked(Utf8JsonWriter writer, IReadOnlyList<string> notChecked)
        => JsonMembers.WriteStrings(writer, "notChecked", notChecked);

    // One finding: the key, the rule, the severity — `error` or
    // `advisory` — the message, and the platform fields that apply
    // (R-003); a member that does not apply writes nothing. The fields
    // are the two writers' below, so this one is only the frame of a
    // finding and where its fields land.
    private static void WriteFinding(Utf8JsonWriter writer, ScanFinding finding)
    {
        writer.WriteStartObject();
        writer.WriteString("key", finding.Key);
        writer.WriteString("rule", finding.RuleId);
        writer.WriteString("severity", finding.IsError ? "error" : "advisory");
        writer.WriteString("message", finding.Message);
        WriteVulnerabilityFields(writer, finding);
        WriteClockFields(writer, finding);
        writer.WriteEndObject();
    }

    // The vulnerability fields of a finding (R-003): the versions the
    // comparison judged — what the component runs and what its channel
    // offers — and the ids of the advisories themselves, the CVEs and
    // those of them the KEV feed pins. A member that does not apply
    // writes nothing.
    private static void WriteVulnerabilityFields(Utf8JsonWriter writer, ScanFinding finding)
    {
        if (finding.InstalledVersion is { } installed)
        {
            writer.WriteString("installedVersion", installed);
        }

        if (finding.LatestVersion is { } latest)
        {
            writer.WriteString("latestVersion", latest);
        }

        JsonMembers.WriteStrings(writer, "cves", finding.Cves);
        JsonMembers.WriteStrings(writer, "kev", finding.Kev);
    }

    // The clock fields of a finding (R-003): when the deadline's clock
    // started, the deadline itself, and the days left of it — negative
    // once overdue. A member that does not apply writes nothing.
    private static void WriteClockFields(Utf8JsonWriter writer, ScanFinding finding)
    {
        if (finding.ClockStart is { } clockStart)
        {
            writer.WriteString("clockStart", Date(clockStart));
        }

        if (finding.Deadline is { } deadline)
        {
            writer.WriteString("deadline", Date(deadline));
        }

        if (finding.DaysLeft is not { } daysLeft)
        {
            return;
        }

        writer.WriteNumber("daysLeft", daysLeft);
    }

    // The round-trip form of the run time, the sidecar's own.
    private static string Iso(DateTimeOffset time) => time.ToString("O", CultureInfo.InvariantCulture);

    // One date as the messages and the metadata state it.
    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
