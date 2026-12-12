using Sy11a.Gate;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.Rules;

// Runs the rules of the gate over one change (case 0010 R-010, R-011).
//
// A rule declares the inputs it needs. A missing input skips the rule and
// the report lists it under notChecked, with the reason.
//
// GitHub is the input R-011 names: at pre-push and before create a GitHub
// that cannot be reached only skips the rules that need it; at local-ci and
// at merge it ends the run with exit 2. The other rules still run, and
// their findings are still in the report.
//
// A rule that ran but could not reach GitHub has no answer: what it found
// is no finding yet, so the rule counts as not checked.
internal static class RuleRunner
{
    // The problem id of a GitHub that could not be reached.
    internal const string GitHubProblemId = GitChangeLoader.GitHubProblemId;

    // The reason a rule that needs the pull request text gets when the run
    // has none.
    internal const string NoPullRequestTextReason =
        "no pull request text: pass --pr, or --title and --body-file";

    // The reason a rule that needs the branch gets when the run has none:
    // a detached HEAD with no --branch and no --pr.
    internal const string NoBranchReason =
        "no branch: a detached HEAD; pass --branch or --pr";

    // The rules, in the order they run; their findings and their signals
    // follow that order in the report.
    public static async Task<RunResult> RunAsync(
        IReadOnlyList<IGitRule> rules,
        RunContext context,
        CancellationToken ct)
    {
        List<Finding> findings = [];
        List<AdvisorySignal> advisory = [];
        List<NotCheckedRule> notChecked = [];
        ToolProblem? problem = null;

        foreach (IGitRule rule in rules)
        {
            if (SkipForMissing(rule, RuleInputs.PullRequestText, context.Change.PullRequest is null, MissingReason(context, NoPullRequestTextReason), notChecked)
                || SkipForMissing(rule, RuleInputs.Branch, context.Change.Branch is null, MissingReason(context, NoBranchReason), notChecked))
            {
                continue;
            }

            if (rule.Needs.HasFlag(RuleInputs.GitHub) && !context.GitHubAvailable)
            {
                ToolProblem? skipped = SkipForGitHub(context.Point, rule.Info.Id, context.GitHubUnavailableReason, notChecked);
                problem ??= skipped;
                continue;
            }

            RuleOutcome outcome = await CheckOrProblemAsync(rule, context, ct).ConfigureAwait(false);
            if (outcome.GitHubUnavailable is { } reason)
            {
                ToolProblem? skipped = SkipForGitHub(context.Point, rule.Info.Id, reason, notChecked);
                problem ??= skipped;
                continue;
            }

            // A rule that could not answer carries the problem that ends the
            // run (exit 2), as a GitHub that cannot be reached does.
            if (outcome.Problem is { } ruleProblem)
            {
                problem ??= ruleProblem;
            }

            findings.AddRange(outcome.Findings);
            advisory.AddRange(outcome.Advisory);
        }

        return new RunResult(findings, advisory, notChecked, problem);
    }

    // The reason an input is missing. A run that went on without GitHub
    // (R-011) has no pull request text because GitHub could not be asked,
    // and not because the caller passed none: the reason of GitHub is the
    // one the report names.
    private static string MissingReason(RunContext context, string reason)
        => context.GitHubAvailable ? reason : context.GitHubUnavailableReason;

    // A rule that reads git itself may meet a git that fails or a command
    // the read-only guard refuses: that is a failure of the tool (SYG-GIT,
    // exit 2), not a crash of the run. The two are one failure of the
    // reader (GitReadException) or a refusal that reached the rule before
    // the reader wrapped it.
    private static async Task<RuleOutcome> CheckOrProblemAsync(IGitRule rule, RunContext context, CancellationToken ct)
    {
        try
        {
            return await rule.CheckAsync(context, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is GitReadException or GitCommandRefusedException)
        {
            return RuleOutcome.GitProblem(rule.Info.Id, ex);
        }
    }

    // A rule that needs an input the run lacks is not checked, with the
    // reason (R-010): the first missing input of a rule is the one the
    // report names.
    private static bool SkipForMissing(
        IGitRule rule,
        RuleInputs input,
        bool missing,
        string reason,
        List<NotCheckedRule> notChecked)
    {
        if (!rule.Needs.HasFlag(input) || !missing)
        {
            return false;
        }

        notChecked.Add(new NotCheckedRule(rule.Info.Id, reason));
        return true;
    }

    // A rule that needs GitHub and has none (R-011): at pre-push and before
    // create the rule is listed as not checked, at local-ci and at merge the
    // run ends with exit 2.
    private static ToolProblem? SkipForGitHub(
        GatePoint point,
        string ruleId,
        string reason,
        List<NotCheckedRule> notChecked)
    {
        if (point is GatePoint.PrePush or GatePoint.PreCreate)
        {
            notChecked.Add(new NotCheckedRule(ruleId, reason));
            return null;
        }

        return new ToolProblem(GitHubProblemId, reason);
    }
}
