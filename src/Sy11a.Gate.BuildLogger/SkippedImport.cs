namespace Sy11a.Gate.BuildLogger;

// One parsed "import was skipped" event (issue #482, decision 0009).
// `ImportingFile` is the importer (`{1}` in the message template), `Line`
// and `Column` are the `{2}`/`{3}` indices, and `Candidates` is the
// absolute-path view of the missing file(s) the reason text gave us (the
// `Exists(...)` arguments for `FalseCondition`, the unevaluated pattern
// for `NoMatches`, the unevaluated path for `MissingFile`, and empty for
// the other three). `Candidates` is what the caller passes to
// `SkippedImportParser.UnderTmpfs` to ask which ones the sandbox hid.
internal sealed record SkippedImport(
    SkippedImportKind Kind,
    string ImportingFile,
    int Line,
    int Column,
    IReadOnlyList<string> Candidates);
