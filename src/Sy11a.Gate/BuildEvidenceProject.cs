using System.Text.Json.Serialization;

namespace Sy11a.Gate;

// One entry per project context in the OUTER configuration, keyed by project full path
// + TargetFramework + Configuration (the Configuration is implicit - the build logger
// only writes outer entries here, so the same row would not match a different
// configuration; the outer configuration is on BuildEvidence itself). The
// TargetFramework is empty when the build has none (a cross-targeting outer build with
// no inner evaluation). Properties are the evaluated properties from the project's own
// Csc evaluation (see Sy11aBuildLogger.BuildProjectEntry); PackageReferences are the
// PackageReference items from the same evaluation, each with the VersionOverride
// metadata when set (plan 0001 M7, T71, fix 3). Tasks is the Csc and
// GenerateMSBuildEditorConfig calls that ran in the project context, in arrival order.
// MsBuildBinPathAgrees (#923, ruling of spec 0001, session 2026-10-27, schema v4) is
// the build-time answer of TrustPathPrefixes.Agree for the recorded MSBuildBinPath
// evaluated property (the trust path NetCoreRoot is derived from), captured where that
// property is captured; written only by the live build's logger (the "hashInputs"
// logger parameter), never item metadata; null (and absent from the JSON) when
// recording was off or the evaluation carried no MSBuildBinPath. Same ruling as
// BuildEvidenceTask.TrustPathAgreement: the lint uses only this recorded answer, not
// its own disk probe at lint time. Unlike TrustPathAgreement's per-item answers it is
// taken at evaluation and NOT rechecked at TaskFinished - a residual the ruling
// accepts: the path names the SDK the gate's own trusted dotnet resolved, so a link
// swap there needs control of the SDK install, not of the built repository.
// Imports (#1246 ruling 1, schema v5; the element location since v6) is the
// files the same evaluation imported, in event order, each once, each with
// the file, line and column of its `<Import>` element (BuildEvidenceImport);
// MSBuild's own SDK files are in it too, so a project that compiles never has
// an empty list. It is REQUIRED (positional, no default), as SkippedImports is
// on BuildEvidence: a record written without the key fails the strict reader,
// and the lint treats an entry with a compile and no import as a tool problem
// (the import events were off).
public sealed record BuildEvidenceProject(
    string ProjectPath,
    string TargetFramework,
    IReadOnlyDictionary<string, string> Properties,
    IReadOnlyList<BuildEvidenceItem> PackageReferences,
    IReadOnlyList<BuildEvidenceTask> Tasks,
    IReadOnlyList<BuildEvidenceImport> Imports,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? MsBuildBinPathAgrees = null);
