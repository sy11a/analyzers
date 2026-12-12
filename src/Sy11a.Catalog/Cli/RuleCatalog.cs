using Sy11a.Catalog.Model;

namespace Sy11a.Catalog.Cli;

internal sealed record RuleCatalog(
    IReadOnlyList<RuleEntry> Rules,
    IReadOnlyDictionary<string, int> PerPackage,
    IReadOnlyList<string> SkippedTypes);