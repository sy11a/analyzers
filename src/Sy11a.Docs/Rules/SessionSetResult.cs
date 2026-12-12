using Sy11a.Gate;

namespace Sy11a.Docs.Rules;

// The result of the session-set check: the findings of the two start sets,
// the findings of the cut-offs of the harnesses and the findings or the
// advisory signals of the drift between the two sets.
internal sealed record SessionSetResult(
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<AdvisorySignal> Advisory);
