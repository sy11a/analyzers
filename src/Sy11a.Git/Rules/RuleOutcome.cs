using Sy11a.Gate;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.Rules;

// What one rule found: the findings it gates on, the advisory signals it
// lists and the reason GitHub could not be reached while it ran (R-011).
// A rule that could not answer at all (a parse that ran out of time or of
// stack) carries the problem that ends the run.
internal sealed record RuleOutcome(
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<AdvisorySignal> Advisory,
    string? GitHubUnavailable,
    ToolProblem? Problem = null)
{
    // The outcome of a rule that found nothing and needed nothing.
    public static RuleOutcome Clean { get; } = new(
        Findings: Array.Empty<Finding>(),
        Advisory: Array.Empty<AdvisorySignal>(),
        GitHubUnavailable: null,
        Problem: null);

    // The outcome of a rule that could not answer: no findings, no
    // signals, and the problem that ends the run (exit 2), as a parse that
    // failed ends it (R-011).
    public static RuleOutcome ProblemOf(string id, string message)
        => new([], [], GitHubUnavailable: null, Problem: new ToolProblem(id, message));

    // The outcome of a rule whose git could not answer: the problem ends
    // the run (exit 2), as a parse that failed ends it (R-011). The
    // message names the rule and what the git said.
    public static RuleOutcome GitProblem(string ruleId, Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return ProblemOf(GitChangeLoader.GitProblemId, $"{ruleId} could not read the repository: {error.Message}");
    }
}
