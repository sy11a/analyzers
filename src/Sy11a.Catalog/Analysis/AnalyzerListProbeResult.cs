namespace Sy11a.Catalog.Analysis;

internal sealed record AnalyzerListProbeResult(IReadOnlyList<string> AnalyzerPaths, string SdkVersion);