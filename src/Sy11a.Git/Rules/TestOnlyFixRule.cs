using Sy11a.Gate;
using Sy11a.Git.Inputs;
using Sy11a.Git.Settings;

namespace Sy11a.Git.Rules;

// SYG0105: a change that changes the tests only, typed as a fix (case
// 0010 R-051).
//
// A fix bumps the patch version and lands under Bug Fixes, but a change to
// the tests alone fixes nothing a user runs: the type of such a change is
// `test`.
//
// The rule belongs to the conventional dialect: the backlog dialect has no
// type (R-031), and a title that is not conventional is SYG0102's. R-012
// does not name this rule, so a bot's pull request is not exempt here.
internal sealed class TestOnlyFixRule : IGitRule
{
    private const string RuleId = "SYG0105";

    public RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "a test-only change typed fix",
        FullDescription: null,
        HelpUri: null,
        Why: "#167, #271, #350 and #355 changed tests only and were typed fix: all four sit under Bug Fixes, and #167 alone cut the patch release 0.9.1",
        Do: "type it test",
        Not: "do not add a production edit to keep the type");

    public RuleInputs Needs => RuleInputs.PullRequestText | RuleInputs.Diff;

    public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
    {
        Dialects.ConventionalTitleParts? parts = TypeRules.Parts(context);
        IReadOnlyList<ChangedPath> changed = context.Change.ChangedPaths;
        if (parts is null || changed.Count is 0)
        {
            return Task.FromResult(RuleOutcome.Clean);
        }

        if (parts.Type != TypeRules.FixType)
        {
            return Task.FromResult(RuleOutcome.Clean);
        }

        IReadOnlyList<string> extraText = context.Settings.GetStrings(GitSettings.SplitCodeAndTextTextKey);
        if (!IsTestOnly(changed, extraText))
        {
            return Task.FromResult(RuleOutcome.Clean);
        }

        PullRequestText pullRequest = context.Change.PullRequest!;
        Finding finding = MessageFinding.Title(
            ruleId: RuleId,
            pullRequest: pullRequest,
            message: "the diff changes only test paths, so the type is test",
            proposedTitle: Dialects.WithType(parts, TypeRules.TestType));

        return Task.FromResult(new RuleOutcome([finding], [], GitHubUnavailable: null));
    }

    // Whether the diff changes test paths only, and at least one path that
    // is no text path (R-051): a diff that changes text paths only is
    // SYG0104's, and the two rules must not fire on the same diff.
    private static bool IsTestOnly(IReadOnlyList<ChangedPath> changed, IReadOnlyList<string> extraText)
    {
        bool notText = false;
        foreach (ChangedPath path in changed)
        {
            if (!PathClasses.IsTest(path.Path))
            {
                return false;
            }

            if (!PathClasses.IsText(path.Path, extraText))
            {
                notText = true;
            }
        }

        return notText;
    }
}
