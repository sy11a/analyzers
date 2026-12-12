namespace Sy11a.Lint.Report;

// One NoWarn-style element scan of a project: where its findings go and which
// element (NoWarn or WarningsNotAsErrors) it reads.
internal sealed record NoWarnScan(
    string RepositoryRoot,
    CompiledProject Project,
    BypassFileCache Cache,
    Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> Groups,
    string ElementName,
    string Suffix);
