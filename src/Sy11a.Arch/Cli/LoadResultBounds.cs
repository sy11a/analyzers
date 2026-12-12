namespace Sy11a.Arch.Cli;

// The bounds of a load result (#1369 S2b, plan section 1.3): one place, and
// a value past a bound is a refusal (SY-SANDBOX), never a truncation - a cut
// result would let the gate judge less than it was told to load.
//
// How they are sized: at least ten times the largest consumer (plan R6;
// measured in the differential run before the wiring merges). The plan's
// estimate for the largest consumer (ui, about 60 projects) is 1-5 MB of
// result plus 0.1-2 MB of generated text; a ref pack names about 170
// metadata references per project. The per-project counts are far above any
// real project; the file cap bounds the sum of everything.
internal static class LoadResultBounds
{
    // The result file: 128 MiB, about 25x the plan's 5 MB estimate.
    public const long MaxFileBytes = 128L * 1024 * 1024;

    // The JSON nesting: the deepest member (projects[].evaluation.items.<name>[])
    // is at depth 6.
    public const int MaxDepth = 16;

    // The projects of one load (ui: about 60; a multi-targeted project counts
    // once per target framework).
    public const int MaxProjects = 4096;

    // The entries of the path table: every document, reference and project
    // file once.
    public const int MaxPaths = 1024 * 1024;

    // Documents, additional documents and analyzer config documents, each
    // list of one project.
    public const int MaxDocumentsPerProject = 100_000;

    // Metadata references of one project (a ref pack: about 170).
    public const int MaxMetadataReferencesPerProject = 4096;

    // Project references of one project, and the evaluated ProjectReference
    // items of one evaluation.
    public const int MaxProjectReferencesPerProject = 4096;

    // Source-generated documents of one project.
    public const int MaxGeneratedPerProject = 10_000;

    // One generated text, and all generated text of the result, in chars
    // (the Regex, Logging, System.Text.Json and LibraryImport output of a
    // whole consumer is 0.1-2 MB).
    public const int MaxGeneratedTextChars = 16 * 1024 * 1024;

    public const long MaxAllGeneratedTextChars = 64L * 1024 * 1024;

    // A path, in UTF-8 bytes (Linux PATH_MAX).
    public const int MaxPathBytes = 4096;

    // A project, assembly, generator, hint, alias, folder or option name.
    public const int MaxNameLength = 512;

    // An evaluated property value. 64 KiB, not the plan's 4 KiB: a property
    // may list patterns over several lines (Sy11aTestRepositoryReadPatterns;
    // the longest in this repository is under 200 chars).
    public const int MaxPropertyValueLength = 64 * 1024;

    // A diagnostic message, a failure reason or an evaluation error.
    public const int MaxMessageLength = 8 * 1024;

    // Load diagnostics. 10 000, not the plan's 1000: a large solution can
    // warn once per project and per reference (Roslyn's "found project
    // reference without a matching metadata reference").
    public const int MaxDiagnostics = 10_000;

    // The evaluated projects beyond the loaded set.
    public const int MaxEvaluationEntries = 10_000;

    // The items of one name of one evaluation (a glob of fixture files).
    public const int MaxItemsPerName = 100_000;

    // An element's line and column.
    public const int MaxLineOrColumn = 10_000_000;

    // Folders of one document, aliases of one reference.
    public const int MaxFolders = 64;

    public const int MaxAliases = 64;

    // Preprocessor symbols, parse features and specific diagnostic options of
    // one project (NoWarn and WarningsAsErrors lists; editorconfig severities
    // are analyzer config documents, not options).
    public const int MaxPreprocessorSymbols = 4096;

    public const int MaxFeatures = 256;

    public const int MaxSpecificDiagnosticOptions = 65_536;

    // The assembly's public key in hex (a 4096-bit RSA key blob is about 1100
    // hex chars).
    public const int MaxPublicKeyHexChars = 8192;

    // Roslyn's highest warning level today is 9999 ("preview").
    public const int MaxWarningLevel = 9999;
}
