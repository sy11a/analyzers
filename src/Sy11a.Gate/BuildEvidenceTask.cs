using System.Text.Json.Serialization;

namespace Sy11a.Gate;

// One entry per recorded task invocation (each Csc call and each
// GenerateMSBuildEditorConfig* call) in the order they ran. TaskAssemblyLocation is
// the assembly the task was loaded from (TaskStartedEventArgs); CommandLine is the
// TaskCommandLineEventArgs command line when the task logged one; Inputs are the
// logged task inputs in arrival order (Csc: every input parameter;
// GenerateMSBuildEditorConfig*: PropertyItems, MetadataItems and FileName only).
// InputFileHashes maps a Csc AdditionalFiles / AnalyzerConfigFiles item spec (as
// logged) to the lower-case hex SHA-256 of the file's bytes when the task's
// inputs were logged; only the live build's logger writes it (the "hashInputs"
// logger parameter), never item metadata; null (and absent from the JSON) when
// hashing was off, e.g. in a binlog replay.
// TrustPathAgreement (#923, ruling of spec 0001, session 2026-10-27, schema v4)
// is documented the same way: it maps a Csc Analyzers / AdditionalFiles /
// AnalyzerConfigFiles item spec (as logged) to the build-time answer of
// TrustPathPrefixes.Agree for every spec that holds a `.` or `..` segment (a
// spec with no such segment gets no entry); only the live build's logger writes
// it (the same "hashInputs" logger parameter), never item metadata; null (and
// absent from the JSON) when recording was off, e.g. in a binlog replay. The
// lint's trust decision for these paths uses only this recorded answer, not its
// own disk probe at lint time - a link swapped between build and lint must not
// change the verdict.
public sealed record BuildEvidenceTask(
    string TaskName,
    string TargetName,
    string TaskAssemblyLocation,
    string? CommandLine,
    IReadOnlyList<BuildEvidenceTaskParameter> Inputs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? InputFileHashes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, bool>? TrustPathAgreement = null);
