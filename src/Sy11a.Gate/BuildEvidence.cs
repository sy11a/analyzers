using System.Collections.Frozen;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Sy11a.Gate;

// The compiler-evidence record the build logger writes (plan 0001 M7, T71): one file
// per build, written by the logger inside the `dotnet build` process the tool starts,
// so nothing the project runs can write or rewrite it. The lint reads it with
// BuildEvidenceReader (T72). SchemaVersion pins the shape; the reader rejects any
// other version as a tool problem.
//
// Projects lists the OUTER configuration only (operator ruling 2026-10-16:
// other-configuration builds are listed, not gated): the gate's verdict runs
// against that configuration. Other configurations that the build reached are
// listed in OtherConfigurations, never silently dropped - they name the
// project, the configuration, the TFMs seen, and whether Csc ran, so the
// report can surface them without re-gating against them.
//
// SkippedImports lists the `<Import>` elements the sandbox's tmpfs hid
// (#482, decision 0009): MSBuild skipped them silently inside the build, and
// the lint checks on the host whether the recorded path exists. The field is
// REQUIRED (positional, no default) so a v3 record written without the key
// fails the strict JSON reader (`RespectRequiredConstructorParameters`) - the
// gate cannot trust a record that does not even name the skips it must check.
public sealed record BuildEvidence(
    int SchemaVersion,
    bool Succeeded,
    string OuterConfiguration,
    IReadOnlyList<BuildEvidenceProject> Projects,
    IReadOnlyList<BuildEvidenceOtherConfiguration> OtherConfigurations,
    IReadOnlyList<BuildEvidenceDiagnostic> Diagnostics,
    IReadOnlyList<string> LoggerErrors,
    IReadOnlyList<BuildEvidenceSkippedImport> SkippedImports)
{
    // v4 (#923, ruling of spec 0001, session 2026-10-27): BuildEvidenceTask
    // carries TrustPathAgreement and BuildEvidenceProject carries
    // MsBuildBinPathAgrees - the build-time link-status answers of
    // TrustPathPrefixes.Agree for the trust paths. The reader rejects any
    // other version as a tool problem, so a v3 record (written without those
    // answers) is refused outright rather than trusted: the gate must not fall
    // back to judging trust paths by probing the disk at lint time (fail
    // closed).
    //
    // v5 (#1246 ruling 1): BuildEvidenceProject carries Imports, the files the
    // evaluation that supplied the properties imported. The lint anchors its
    // build-file findings at the in-repository ones; a v4 record names none,
    // so it is refused rather than read as "imports nothing".
    //
    // v6 (#1246 follow-up, T2b): every entry of BuildEvidenceProject.Imports
    // also names the importing file and the line and column of its `<Import>`
    // element, so a finding whose imported file cannot hold it (outside the
    // repository, missing at lint time, build output) anchors at the element
    // that pulled the file in. The new fields are required on every entry
    // (positional, no default on BuildEvidenceImport), so a record that
    // claims v6 but lacks them fails the strict reader, exactly as a v3
    // record without SkippedImports does.
    public const int CurrentSchemaVersion = 6;

    // One strict set of JSON options, used by both the writer and the reader. The
    // record is machine-written, so the reader does not skip comments, does not
    // allow trailing commas, and is not case-insensitive; anything else is a bad
    // record.
    public static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    // The fixed evaluated-property list, in one place (M7 T71). The logger
    // records exactly these evaluation properties: the ProjectPropertyNames.Expected
    // contract that the lint's checks read, plus six M7 names the logger itself
    // uses (Language, IntermediateOutputPath, OutDir, MSBuildProjectDirectory,
    // MSBuildBinPath, Configuration) that the lint derives through other means.
    public static readonly FrozenSet<string> EvaluatedPropertyNames = new[]
    {
        "TreatWarningsAsErrors",
        "CodeAnalysisTreatWarningsAsErrors",
        "EnforceCodeStyleInBuild",
        "GenerateDocumentationFile",
        "EnableNETAnalyzers",
        "RunAnalyzers",
        "RunAnalyzersDuringBuild",
        "AnalysisLevel",
        "AnalysisMode",
        "AnalysisLevelDesign",
        "AnalysisModeDesign",
        "AnalysisLevelDocumentation",
        "AnalysisModeDocumentation",
        "AnalysisLevelGlobalization",
        "AnalysisModeGlobalization",
        "AnalysisLevelInteroperability",
        "AnalysisModeInteroperability",
        "AnalysisLevelMaintainability",
        "AnalysisModeMaintainability",
        "AnalysisLevelNaming",
        "AnalysisModeNaming",
        "AnalysisLevelPerformance",
        "AnalysisModePerformance",
        "AnalysisLevelSingleFile",
        "AnalysisModeSingleFile",
        "AnalysisLevelReliability",
        "AnalysisModeReliability",
        "AnalysisLevelSecurity",
        "AnalysisModeSecurity",
        "AnalysisLevelStyle",
        "AnalysisModeStyle",
        "AnalysisLevelUsage",
        "AnalysisModeUsage",
        "Sy11aAnalyzersVersion",
        "Sy11aAuditedSdkVersion",
        "Sy11aAnalyzersPackageDir",
        "NETCoreSdkVersion",
        "NuGetPackageRoot",
        "NetCoreRoot",
        "Sy11aSdkDirVersion",
        "ManagePackageVersionsCentrally",
        "CentralPackageVersionOverrideEnabled",
        "Sy11aTestTier",
        "IsTestProject",
        "IsTestingPlatformApplication",
        "Sy11aTestSupport",
        "GeneratedMSBuildEditorConfigFile",
        "GenerateMSBuildEditorConfigFile",
        "Sy11aEvalIsTestProject",
        "Sy11aEvalIsTestingPlatformApplication",
        "Sy11aEvalTestTier",
        "Sy11aEvalTestSupport",
        "Sy11aShapeComputed",
        "Sy11aShapeHasXunit3",
        "Sy11aShapeXunit3Inline",
        "Sy11aShapeXunit3Version",
        "Sy11aShapeTargetFrameworks",
        "Sy11aShapeReferenceTargetFrameworks",
        "Sy11aShapeMtpProperties",
        "Sy11aShapeHasCoverletMtp",
        "Sy11aShapeCoverletMtpInline",
        "Sy11aShapeCoverletMtpVersion",
        "Sy11aGeneratedCodeConfigFile",
        "BaseIntermediateOutputPath",
        "BaseOutputPath",
        "Language",
        "IntermediateOutputPath",
        "OutDir",
        "MSBuildProjectDirectory",
        "MSBuildBinPath",
        "Configuration",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
}
