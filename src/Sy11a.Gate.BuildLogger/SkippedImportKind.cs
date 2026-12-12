namespace Sy11a.Gate.BuildLogger;

// The reason MSBuild skipped an import (issue #482, decision 0009). The
// enum value names become the `Kind` string the build record stores - the
// parser's `TryClassifyReason` matches the reason text in the message
// and returns the matching member rather than relying on the names being
// in sync with anything else, but renaming a member here would still change
// the record's Kind string and break every consumer that compares on it.
// `FalseCondition`, `NoMatches` and `MissingFile` are the path-bearing
// import-skip kinds. `FalseCondition` pulls every `Exists(...)` argument
// from the evaluated form of the condition; `NoMatches` and `MissingFile`
// carry the Import's `Project` attribute (a wildcard pattern for
// `NoMatches`, a literal path for `MissingFile` - both MSBuild-escaped
// with `%XX` hex for special chars). `EmptyFile` and `InvalidFile` carry
// the file path (a non-empty path - the file existed and was rejected).
// `ExpressionEvaluatedToEmpty` carries no path (no file was named).
// `CouldNotResolveSdk` is not a skip of a specific `<Import>` at all:
// MSBuild raises it on a separate code path when an SDK cannot be
// resolved, and the recorder routes that event to the parser here too so
// the report can name the SDK-resolution failure rather than treating it
// as an unrecognised MSBuild message.
internal enum SkippedImportKind
{
    FalseCondition,
    NoMatches,
    MissingFile,
    EmptyFile,
    InvalidFile,
    ExpressionEvaluatedToEmpty,
    CouldNotResolveSdk,
}
