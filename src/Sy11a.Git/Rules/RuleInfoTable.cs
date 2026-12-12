using Sy11a.Gate;

namespace Sy11a.Git.Rules;

// The rules of the gate (case 0010 R-140). The rules arrive one slice at a
// time, and each of them lands here with the text the report shows.
internal static class RuleInfoTable
{
    // The rules, in the order they run: the ids of the rules are in the
    // order of R-140.
    public static IReadOnlyList<IGitRule> All { get; } =
    [
        new BranchNameRule(),
        new TitleRule(),
        new SquashParseRule(),
        new TypeAgainstDiffRule(),
        new TestOnlyFixRule(),
        new GateSignalsRule(),
        new SquashOnlyRule(),
        new AttributionRule(),
        new OwnedFilesRule(),
        new LocalOnlyFilesRule(),
        new SplitCodeAndTextRule(),
        new ClosingKeywordRule(),
        new ProjectInSolutionRule(),
        new GeneratedIgnoredRule(),
        new GeneratedTrackedRule(),
        new EditorExcludesRule(),
    ];

    // The rules as the report names them.
    public static IReadOnlyList<RuleInfo> Infos { get; } = [.. All.Select(static rule => rule.Info)];
}
