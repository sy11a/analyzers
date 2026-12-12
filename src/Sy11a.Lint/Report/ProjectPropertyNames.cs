namespace Sy11a.Lint.Report;

// The exact list of prop names the consumers read (item 4 of M3 fix 5, plus the seven
// M4a names the package and SDK recording add, plus the four test-tier names, the
// ten test-project shape facts of case 0002 and the three R-038 generated-code
// names). These are the names the checks read from `CompiledProject.Properties`; a
// name the logger's record does not carry is stored as the empty string (the value
// the old per-project manifest used to write for a property the build did not set).
// Compare against `BuildEvidence.EvaluatedPropertyNames` (the fixed evaluated-
// property list the logger records) -- that set is a superset driven by the
// logger's needs (Language, IntermediateOutputPath, OutDir, MSBuildProjectDirectory,
// MSBuildBinPath), while this array is the consumer contract.
internal static class ProjectPropertyNames
{
    public static readonly string[] Expected =
    [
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
        // The exact generated editorconfig path and the generator switch recorded
        // for review-3 must-fix 1: the lint can then exempt exactly that file and
        // verify what the analyzers are fed.
        "GeneratedMSBuildEditorConfigFile",
        "GenerateMSBuildEditorConfigFile",
        // The evaluation-time tier inputs (round-6 review of 0002 M1, should-fix 2):
        // the logger captures IsTestProject, IsTestingPlatformApplication and
        // Sy11aTestTier at evaluation time, next to the run-time values the
        // compiler saw, so the lint can report a target that flips a tier input
        // between evaluation and compile (SY-TIERLIST).
        "Sy11aEvalIsTestProject",
        "Sy11aEvalIsTestingPlatformApplication",
        "Sy11aEvalTestTier",
        "Sy11aEvalTestSupport",
        // The test-project shape facts SYT0003-SYT0006 and SYT0009 read (case 0002):
        // computed by the package's Sy11aComputeTestShape target just before the
        // generated editorconfig is written; empty for non-test projects. The lint
        // compares the generated editorconfig against these recorded values, so a
        // consumer cannot strip a CompilerVisibleProperty item or rewrite the
        // file without a finding.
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
        // The package's per-file generated-code editorconfig of R-038 (#121): the
        // exact path the package's evaluation-time Sy11aGeneratedCodeConfigFile
        // property holds (what Sy11aAddGeneratedCodeConfig feeds the compiler), plus
        // the obj and bin roots the package's inline task filters compile items
        // against, recorded as full paths. The lint recomputes the file's expected
        // content from the recorded compile items and verifies what the compiler
        // received (SY-GENERATED).
        "Sy11aGeneratedCodeConfigFile",
        "BaseIntermediateOutputPath",
        "BaseOutputPath",
    ];
}

