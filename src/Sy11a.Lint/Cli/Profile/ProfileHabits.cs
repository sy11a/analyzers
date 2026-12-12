using Sy11a.Gate.Variants;
using Sy11a.Gate.Workspace;

namespace Sy11a.Lint.Cli.Profile;

// 0006 step 4 plan items 17 to 19 (S4): the per-file habit result for one
// profile run (case 0006 R-044). Carries the deviation warnings the step
// emits (one per head-side site whose variant is not the file's variant)
// and the Drops check the report builder calls per failing finding. The
// rule: a finding of a family the file has a habit for is dropped only
// when its START position lies inside a head-side site the counter
// counted on a changed line (one of that family's DroppableSites);
// the field-prefix (IDE1006) family keeps the exact four-field span
// match. A finding whose span only happens to cover a counted site
// (a whole-statement finding around a nested site, e.g. RCS1004 on an
// outer if-else or RCS1002 on an outer block) stays in the report:
// the site is nested inside the finding, not the other way round. An
// uncounted spot on a changed line (e.g. VarVsExplicitCounter skips
// `var x = Compute();`, foreach, deconstruction, and `out var`) also
// stays: the counter's DroppableSites is empty for that spot, so no
// habit warning can replace the analyzer finding, so the report keeps it
// (track C: when in doubt, report). A finding at a counted site whose
// variant FOLLOWS the file's habit is dropped silently: the analyzer
// finding is dropped on purpose because the file's habit wins, and the
// site follows the habit, so there is no deviation to warn about.
//
// Warnings are sorted by ProfileHabitStep.WarningComparer, a total order,
// so the JSON the report serialises is deterministic.
internal sealed class ProfileHabits
{
    // The per-file families the file has a habit for. The drop check
    // walks this list; an analyzer finding may be dropped only when its
    // START position lies inside one of these families' DroppableSites
    // (the head-side counted sites) - the field-prefix carve-out uses
    // the exact four-field span match. The path comparison is ordinal
    // so a ChangedLines key ('/'-separated, repository-relative) is the
    // shape ProfileFinding.Path carries.
    private readonly IReadOnlyDictionary<string, IReadOnlyList<FileHabitFamily>> _files;

    internal ProfileHabits(
        IReadOnlyList<ProfileFinding> warnings,
        IReadOnlyDictionary<string, IReadOnlyList<FileHabitFamily>> files)
    {
        Warnings = warnings;
        _files = files;
    }

    // The deviation warnings the step produced, one per head-side site
    // whose variant is not the file's variant. Each carries the
    // family's FirstRuleId, level "warning", kind "consistency", effect
    // "warn", the head path (ChangedLines key, '/'-separated), and the
    // 1-based line/column span of the deviation (the site's HabitSpan
    // carries SARIF's 1-based line/column directly - no Roslyn 0-based
    // conversion is needed). Sorted by path (ordinal), then StartLine,
    // then StartColumn (the full order is WarningComparer's).
    public IReadOnlyList<ProfileFinding> Warnings { get; }

    // True when the file at `path` has a habit for a family whose
    // `RuleIds` contain `ruleId` (ordinal) AND the finding STARTS
    // inside one of that family's head-side counted sites
    // (DroppableSites). The IDE1006 carve-out: a finding of the
    // field-prefix family is dropped only when its 1-based span equals
    // one of that family's DroppableSites in this file exactly; any
    // other IDE1006 finding is plain consistency and stays in the
    // report. Every other family drops only when the finding's start
    // position lies inside one of its DroppableSites - an analyzer
    // finding that only covers a counted site from outside (a
    // whole-statement finding around a nested site, e.g. RCS1004 on
    // an outer if-else, RCS1002 on an outer block) stays: the site is
    // nested inside the finding's span, not the other way round, and
    // no habit warning replaces the analyzer finding. An uncounted
    // spot on a changed line (e.g. `var x = Compute();` when the
    // counter skips it) stays for the same reason: the counter's
    // DroppableSites is empty for that spot, so no habit warning can
    // replace the analyzer finding (track C: when in doubt, report).
    // The endLine/endColumn parameters are needed only for the
    // field-prefix carve-out; every other family works off the start.
    public bool Drops(string ruleId, string path, int startLine, int startColumn, int endLine, int endColumn)
    {
        ArgumentNullException.ThrowIfNull(ruleId);
        ArgumentNullException.ThrowIfNull(path);

        if (!_files.TryGetValue(path, out IReadOnlyList<FileHabitFamily>? families))
        {
            return false;
        }

        foreach (FileHabitFamily family in families)
        {
            if (!family.RuleIds.Contains(ruleId, StringComparer.Ordinal))
            {
                continue;
            }

            bool isFieldPrefix = string.Equals(family.Family, VariantFamilies.FieldPrefix, StringComparison.Ordinal);
            bool dropped = isFieldPrefix
                ? AnySite(family, site => SpanMatchesSite(site, startLine, startColumn, endLine, endColumn))
                : AnySite(family, site => StartsInSite(site, startLine, startColumn));
            if (dropped)
            {
                return true;
            }
        }

        return false;
    }

    // True when `test` holds for one of `family.DroppableSites`: the
    // head-side sites the counter counted on a changed line that the
    // family's drop test accepted. Two tests use it:
    //   - StartsInSite, for every family but field-prefix: a site that
    //     contains the finding's start may itself be fully contained by
    //     the finding (a counted identifier whose analyzer rule covers
    //     more than the site) - the test fires either way. A finding
    //     that merely covers a counted site from outside (a
    //     whole-statement finding around a nested site, e.g. RCS1004 on
    //     an outer if-else or RCS1002 on an outer block) stays in the
    //     report: the site is nested inside the finding's span, not the
    //     other way round;
    //   - SpanMatchesSite, the IDE1006 carve-out: the finding's 1-based
    //     (startLine, startColumn, endLine, endColumn) must equal the
    //     site's HabitSpan on every dimension. The sites are the ones the
    //     field-prefix drop test (FileHabit.IsDroppable) accepted, so they
    //     are the only sites an IDE1006 finding at the head can match; a
    //     site's HabitSpan already carries SARIF's 1-based line and
    //     column, so the comparison is four straight integer equals.
    private static bool AnySite(FileHabitFamily family, Func<HabitSpan, bool> test)
    {
        foreach (HabitSpan site in family.DroppableSites)
        {
            if (test(site))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SpanMatchesSite(
        HabitSpan site,
        int startLine, int startColumn,
        int endLine, int endColumn)
    {
        return site.StartLine == startLine
            && site.StartColumn == startColumn
            && site.EndLine == endLine
            && site.EndColumn == endColumn;
    }

    // True when the finding's 1-based (startLine, startColumn) lies inside
    // the site's [site.start, site.end) half-open span. The half-open
    // convention keeps site.start a drop and site.end NOT a drop, so a
    // finding whose start coincides with the site's end (the boundary
    // between two adjacent sites) is not dropped here. A zero-width
    // finding (start == end on the same line/column) at the site's
    // start IS dropped: site.start <= finding.start < site.end makes
    // site.start itself a drop, so the special-case branch the old
    // overlap test needed is gone. Positions are compared lex on
    // (line, column); a single integer projection of the pair risks
    // overflowing past line boundaries and smearing an "end-of-line L
    // col MAX" with a "start of line L+1 col 1", so the tuple
    // comparison is the safe shape.
    private static bool StartsInSite(
        HabitSpan site,
        int startLine, int startColumn)
    {
        return !LexLess(startLine, startColumn, site.StartLine, site.StartColumn)
            && LexLess(startLine, startColumn, site.EndLine, site.EndColumn);
    }

    // Lexicographic (line, column) ordered less-than. Two positions are
    // compared first by line; only when the lines are equal do the
    // columns compare. Carrying the tuples around keeps the column wrap
    // safe (an "end of line L col MAX" precedes "start of line L+1 col 1"
    // without overflow arithmetic).
    private static bool LexLess(int leftLine, int leftColumn, int rightLine, int rightColumn)
    {
        if (leftLine != rightLine)
        {
            return leftLine < rightLine;
        }

        return leftColumn < rightColumn;
    }
}
