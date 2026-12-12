namespace Sy11a.Gate;

// One successful import of one evaluation (#1246 ruling 1; the element
// location since schema v6): the full path of the imported file, plus the
// file, line and column of the `<Import>` element MSBuild names as the
// importer (ProjectImportedEventArgs.ProjectFile, LineNumber,
// ColumnNumber). The lint anchors a finding at the imported file when the
// file can hold it; when it cannot (outside the repository, missing at
// lint time, build output), it anchors at the recorded `<Import>` element
// instead, so a file the lint cannot read still points at the repository
// line that pulled it in.
// Every field is REQUIRED (positional, no default), as SkippedImports is
// on BuildEvidence: a record that claims the new schema version but lacks
// one fails the strict JSON reader (`RespectRequiredConstructorParameters`)
// and is refused as a tool problem - the same fail-closed shape as the
// schema-v4 SkippedImports handling.
public sealed record BuildEvidenceImport(
    string Path,
    string ImportingFile,
    int Line,
    int Column);
