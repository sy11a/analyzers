namespace Sy11a.Deps.Inputs;

// One `UsingTask` element that carries a `TaskFactory` attribute and
// whose body names an escape token (issue #993, R-f, narrowed by
// ruling 2), or under which a `Code` element carries a `Source`
// attribute (review 1059, minor — the body then lives in the external
// file the attribute names, where the token scan sees nothing, so the
// element refuses without the scan): an inline code task —
// RoslynCodeTaskFactory,
// CodeTaskFactory — whose body the gate reads as text at most, so it
// is refused wherever it sits, in a project, in the props or in any
// evaluated file. The token refusal holds
// ONLY when the element's whole text — the `<Code>`
// included — names one of the tokens a cross-project build escape
// spells (`BuildProjectFile`, `BuildProjectFilesInParallel`,
// `TargetFramework`, `TargetFrameworks`); a body naming none and
// carrying no external `Source` is the
// stated boundary of a static reader (`CrossProjectWriteRules`), not
// a refusal. The
// record carries the task's own name as written (null when the
// element names none), the raw factory text, and the element's place
// in the file and in the evaluation order. A record, because the
// document is data with value equality, and the walks refuse the
// first of the list whole.
internal sealed record MsBuildCodeTask(
    string? TaskName,
    string Factory,
    string Path,
    int Line,
    int Order);
