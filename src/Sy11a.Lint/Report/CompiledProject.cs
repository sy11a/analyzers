using Sy11a.Gate;

namespace Sy11a.Lint.Report;

internal sealed record CompiledProject(
    string ProjectName,
    string TargetFramework,
    string SarifPath,
    string? ProjectPath = null)
{
    public IReadOnlyDictionary<string, string> Properties { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
    public IReadOnlyList<string> NoWarn { get; init; } = [];
    public IReadOnlyList<string> WarningsNotAsErrors { get; init; } = [];
    public IReadOnlyList<string> ConfigFiles { get; init; } = [];
    public IReadOnlyList<string> CompileFiles { get; init; } = [];
    public IReadOnlyList<string> PackageReferences { get; init; } = [];
    public IReadOnlyDictionary<string, string> VersionOverrides { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<string> Analyzers { get; init; } = [];
    public IReadOnlyList<string> AdditionalFiles { get; init; } = [];
    // the compile-time SHA-256 of the Csc AdditionalFiles / AnalyzerConfigFiles, keyed by the collapsed path and, when the #867 rule kept a raw spelling, also under that spelling; empty when the live logger did not hash (msbuild mode, issue #478)
    public IReadOnlyDictionary<string, string> InputFileHashes { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
    // #867: collapsed ConfigFiles path -> the raw spelling the trust rule kept (a link or an unresolvable prefix before a `.`/`..` segment); the config trust decisions refuse it
    public IReadOnlyDictionary<string, string> RawConfigSpellings { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
    public IReadOnlyList<string> CompilerVisibleProperties { get; init; } = [];
    public IReadOnlyList<string> IntermediateDirectories { get; init; } = [];
    public IReadOnlyList<string> OutputDirectories { get; init; } = [];
    // #1246 ruling 1: the files the evaluation that supplied Properties imported, in event order, as the build logger
    // recorded them; since schema v6 (T2b) each entry also names the importing file and the line and column of its
    // <Import> element, which anchors a finding when the imported file cannot hold it (BypassFileCache.ImportAnchors)
    public IReadOnlyList<BuildEvidenceImport> Imports { get; init; } = [];

    public bool IsBuildOutput(string path, BypassFileCache cache) => IsBuildOutput(path, cache.Tracked);

    public bool IsBuildOutput(string path, TrackedFiles tracked)
    {
        if (tracked.GitAvailable)
        {
            return !tracked.IsTracked(path) && IntermediateDirectories.Concat(OutputDirectories).Any(d => PathHelper.IsUnder(path, d));
        }

        if (ProjectPath is null)
        {
            return false;
        }

        string? projectDirectory = Path.GetDirectoryName(ProjectPath);
        if (string.IsNullOrEmpty(projectDirectory))
        {
            return false;
        }

        return PathHelper.IsUnder(path, Path.Combine(projectDirectory, "bin"))
            || PathHelper.IsUnder(path, Path.Combine(projectDirectory, "obj"));
    }
}
