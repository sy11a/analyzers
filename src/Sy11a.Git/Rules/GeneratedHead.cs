using Sy11a.Git.Inputs;

namespace Sy11a.Git.Rules;

// The head a generated-output rule checks (case 0010 R-068 to R-070): the
// reader, the commit, the paths it tracks and the names of the set.
internal sealed record GeneratedHead(IGitReader Git, string Sha, IReadOnlyList<string> Files, IReadOnlySet<string> Names)
{
    // The present and the producible set directories of the head.
    public IReadOnlyList<string> PresentOrProducible() => GeneratedSet.PresentOrProducible(Files, Names);
}
