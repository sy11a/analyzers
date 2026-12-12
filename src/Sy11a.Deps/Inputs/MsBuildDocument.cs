namespace Sy11a.Deps.Inputs;

// What one project or props file states (case 0011 R-001): the
// `TargetFramework`/`TargetFrameworks` elements in evaluation order —
// only those MSBuild evaluates, a `PropertyGroup` of the `Project`
// itself — the same names anywhere else, kept as strays for the
// resolver to refuse; every property definition from that same place,
// in file order with its conditioned flag, the definitions a `$(Name)`
// may resolve to; the definitions of the watched names — the
// moniker-overriding and import-hook properties (`MsBuildFile`)
// — from every other place too, under a `Target`, in an item's
// metadata, in a `ProjectExtensions`, kept as strays the same way;
// every `Import` with its line; every SDK name the file declares
// — the root's `Sdk` attribute, `Sdk` elements, an `Import`'s `Sdk` —
// for the resolver's allowlist; the crossing tasks (issue #993,
// review 2026-10-30) — any element inside a `Target` that
// carries a `Projects` attribute, kept for the walks to judge by the
// allowlist contract; the property definitions from inside `Target`
// subtrees, whatever their names (review r40, M2), kept as the lookup
// the contract refuses a `$(Name)` defined under a `Target` on; the
// item metadata that names a property outside the cross-project
// allowlist (R-d), the `Exec` commands that name a build and the
// `UsingTask` bodies that name an escape token (R-f) — each kept as
// its own stray list for the walks to refuse wherever it sits. The
// strays' family has one more member: an `Import` at a place MSBuild
// never reads one from — under a `Choose` branch
// (`MsBuildInvalidPlaceImport`) — kept as its own list the two walks
// refuse by name, never folded. A record, because the document is
// data with value equality.
internal sealed record MsBuildDocument(
    IReadOnlyList<MsBuildTargetFramework> TargetFrameworks,
    IReadOnlyList<MsBuildTargetFramework> StrayTargetFrameworks,
    IReadOnlyList<MsBuildProperty> Properties,
    IReadOnlyList<MsBuildProperty> StrayProperties,
    IReadOnlyList<MsBuildImport> Imports,
    IReadOnlyList<MsBuildInvalidPlaceImport> InvalidPlaceImports,
    IReadOnlyList<MsBuildSdk> Sdks,
    IReadOnlyList<MsBuildCrossProjectWrite> CrossProjectWrites,
    IReadOnlyList<MsBuildProperty> TargetProperties,
    IReadOnlyList<MsBuildProperty> StrayItemMetadata,
    IReadOnlyList<MsBuildCodeTask> CodeTasks,
    IReadOnlyList<MsBuildExec> Execs)
{
    // Whether the document carries target framework text in a position
    // that may decide the frameworks (issue #971): a declaration — an
    // element the reader collected as evaluated, `TargetFrameworks`
    // above — or a stray outside a `Target`/`UsingTask` subtree, in an
    // item's metadata, in a `ProjectExtensions`, at the top level. The
    // same names inside such a subtree are execution-time text and no
    // mention, and text in comments or in attributes is collected by
    // nothing, so it is no mention either. A crossing task (issue
    // #993) is no mention either: it decides ANOTHER project's
    // frameworks, and its own refusal names it, so the mention rule
    // that judges this file's own frameworks does not count it; the
    // R-d metadata and R-f strays are judged by their own refusals,
    // not the mention. The response file, whose lines are not XML, is
    // judged on its whole text by the caller.
    public bool MentionsTargetFramework
    {
        get
        {
            return TargetFrameworks is [_, ..]
                || StrayTargetFrameworks.Any(static stray => !stray.UnderTargetOrUsingTask);
        }
    }
}
