namespace Sy11a.Gate.Affected;

// #1368 C3: the empty change set short-circuit of the `--affected` runs of
// sy11a-test and sy11a-lint. (sy11a-arch has none: its nothing-affected
// report carries the rule passes over the whole solution, which need the
// workspace load.) When GitChanges reports no changed
// file - tracked or untracked, against the base, exactly as GetAsync
// returns them - AffectedSelector answers Nothing for every graph (no file
// names a project and no file is a full-build reason), so the run writes its
// nothing-affected report before the restore and the graph read.
//
// The trade-off, accepted (#1368 C3: with no changed file there is nothing
// to check): the selection cannot change, but the exit can. A solution that
// cannot be restored or read, with an empty change set, was exit 2 (SY-BUILD
// / SY-GRAPH) on the full path and is now exit 0, nothing-affected: the
// restore and the graph read that would have failed do not run. The arch
// keeps its full path (#1403). Any non-empty change set (a build
// file, the lock file, global.json, nuget.config, a policy file included)
// goes the full way; a git failure never reaches here, it keeps its own
// error path.
//
// Where the restore and the graph read succeed, the report the short-circuit
// writes is the one the full path writes for an empty change set; the only trace of the short-circuit is its `phase:`
// line on stderr (opt-in, PhaseTiming), so a default run's stderr, SARIF,
// JSON and Markdown are what the full path gives.
public static class EmptyChangeSet
{
    // The name of the phase line the short-circuit writes.
    public const string Phase = "short-circuit-empty-change-set";

    // Whether the change set holds no changed file at all.
    public static bool Holds(ChangeSet changeSet)
    {
        ArgumentNullException.ThrowIfNull(changeSet);
        return changeSet.ChangedFiles.Count is 0;
    }

    // Writes the nothing-affected report of the short-circuit and its
    // phase line; the result is the report's (the exit code).
    public static T Report<T>(Func<T> writeReport, TextWriter? error = null)
        => PhaseTiming.Time(Phase, writeReport, error);
}
