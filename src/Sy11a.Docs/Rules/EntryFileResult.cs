using Sy11a.Gate;

namespace Sy11a.Docs.Rules;

// The result of the entry-file rule: the findings it found, the advisory
// signals it lists, and the paths of the findings that are about a symlink
// of an entry file.
internal sealed record EntryFileResult(
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<AdvisorySignal> Advisory,
    IReadOnlyList<string> LinkFindingPaths);
