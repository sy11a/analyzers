using Sy11a.Gate;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.Rules;

// The one frame of the generated-output rules SYG0114 to SYG0116 (case
// 0010 R-068 to R-070): a run without git, or a change that does not touch
// what the rule depends on, reads nothing; otherwise the head's paths are
// listed once and the rule checks them.
//
// A git that cannot answer, at the listing or at a read of the rule, is a
// failure of the tool (SYG-GIT, exit 2), not a crash of the run and not a
// pass (R-011); the message names the rule.
internal abstract class GeneratedOutputCheck : IGitRule
{
    public abstract RuleInfo Info { get; }

    // The runner skips a rule only for a missing pull request text, a
    // missing branch or an unreachable GitHub; the diff is always loaded,
    // so the flag says the rule checks the change, of which the head tree
    // is a part.
    public RuleInputs Needs => RuleInputs.Diff;

    public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);

        IGitReader? git = context.Git;
        if (git is null || !IsTriggered(context.Change))
        {
            return RuleOutcome.Clean;
        }

        try
        {
            string sha = context.Change.HeadSha;
            IReadOnlyList<string> files = await git.ListFilesAtAsync(sha, ct).ConfigureAwait(false);
            GeneratedHead head = new(git, sha, files, GeneratedSet.Names(context.Settings));
            return await CheckHeadAsync(head, ct).ConfigureAwait(false);
        }
        catch (GitReadException error)
        {
            return RuleOutcome.GitProblem(Info.Id, error);
        }
    }

    // Whether the change touches what the rule's answer depends on.
    protected abstract bool IsTriggered(GitChange change);

    // The check of the listed head.
    protected abstract Task<RuleOutcome> CheckHeadAsync(GeneratedHead head, CancellationToken ct);
}
