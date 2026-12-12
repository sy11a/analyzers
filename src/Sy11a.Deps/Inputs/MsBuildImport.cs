namespace Sy11a.Deps.Inputs;

// One `Import` element of a project or props file (case 0011 R-001): the
// file and the line the import is written at, an `Import` anywhere and
// `Sdk`-attribute imports included. MSBuild evaluates an import in place,
// so an import evaluated after a target framework element may change it,
// and the resolver judges the evaluation order, not the lines the two are
// written at. The order is the element's place in the file's evaluation
// order, the position a definition compares against when the resolver
// asks what an import lies between. The raw `Project` attribute value
// and the element's own `Condition` flag are carried for the chain walk
// (issue #966): its recognizer (`ChainImport`) reads them — and the
// `Sdk` flag too, for an `Sdk`-attribute import is not the idiom
// however its `Project` reads (review r34, n4) — to tell the one
// documented `GetPathOfFileAbove` idiom the gate follows from every
// other spelling, which stays refused. The raw `Condition` text, and
// whether the element carries an `Sdk` attribute at all, are carried
// for the literal walk too (issue #971): its recognizer
// (`LiteralImport`) reads the condition's text — a chain import
// carries none — and admits no `Sdk`-attribute import, which stays
// refused as today. The text is the place's fold (issues #1066 and
// #1067): the element's own `Condition` and each enclosing
// `ImportGroup`'s `Condition` joined — one part standing alone, two
// or more parenthesized each with `and` — and the `Conditioned` flag
// true exactly when the fold is not null, so the recognizers judge
// the folded text by its shape and refuse the rest by the flag: the
// record's invariant is `Conditioned` ⇔ `Condition` is not null, and
// the reader keeps it by construction. An `Import` at a place MSBuild
// never reads one from — under a `Choose` branch — is no import here
// at all: the reader collects it as `MsBuildInvalidPlaceImport`, and
// the walks refuse it by name, never folding a branch's condition
// into this record (review #1090, M1). The fold's parts are carried
// beside the joined text (`ConditionParts`) for the recognizer that
// scans the text for `$(` references to judge each part alone: a
// part's unclosed `$(Name` reads closed in the joined text — the
// wrapper's own parenthesis completes it — and must refuse as what
// it is (review #1090, N1).
internal sealed record MsBuildImport(
    string Path,
    int Line,
    int Order,
    string? Project,
    bool Conditioned,
    string? Condition,
    IReadOnlyList<string> ConditionParts,
    bool HasSdk);
