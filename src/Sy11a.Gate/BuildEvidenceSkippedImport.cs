namespace Sy11a.Gate;

// One skipped `<Import>` whose candidate path lies under a sandbox tmpfs
// mount (issue #482, decision 0009). MSBuild skips an `<Import
// Condition="Exists('/tmp/...')"/>` silently inside the sandbox - the
// condition's Exists() is false because the closed tmpfs hides the file,
// and a skip raises no diagnostic - while the host build would have
// imported it. The logger records each such skip here and the lint checks
// on the host whether Path exists: a path the host has and the sandbox
// could not see is the whole defect this record column exists for.
// Kind is the SkippedImportKind name (MSBuild's own reason text is not
// carried over: the parser maps it to the closed set of reasons), and
// ImportingFile / Line / Column locate the `<Import>` element that MSBuild
// named as the importer.
public sealed record BuildEvidenceSkippedImport(
    string Kind,
    string ImportingFile,
    int Line,
    int Column,
    string Path);