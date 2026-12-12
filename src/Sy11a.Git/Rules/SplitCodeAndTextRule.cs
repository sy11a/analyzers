using Sy11a.Gate;
using Sy11a.Git.Inputs;
using Sy11a.Git.Settings;

namespace Sy11a.Git.Rules;

// SYG0111: code and text in one pull request (case 0010 R-064).
//
// A repository names in `git.splitCodeAndText` the code paths and the text
// paths it keeps apart. The operator reviews a code pull request, and the
// session merges a text pull request itself (AGENTS.md), so code in a text
// pull request skips the review of the operator. A pull request that
// changes both hides the text from the reviewer of the code, and the text
// lands in the changelog of the code change.
//
// The rule reads the paths of the diff and nothing else: every status
// counts, an added text file is as much a text change as an edited one.
//
// A release or dependency-update pull request of a bot (R-012, by branch
// and title, `Dialects.IsBotExempt`) changes code and text together by
// design, so the rule does not check it.
internal sealed class SplitCodeAndTextRule : IGitRule
{
    private const string RuleId = "SYG0111";

    // The message of the commit that moves the text changes out of the
    // change.
    private const string MoveMessage = "chore: move the text changes to their own pull request";

    public RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "code and text in one pull request",
        FullDescription: null,
        HelpUri: null,
        Why: "AGENTS.md: the operator reviews code pull requests and the session merges text pull requests itself, so code in a text pull request skips review",
        Do: "move the text changes to their own pull request",
        Not: "do not move a text file under a code path to pass");

    public RuleInputs Needs => RuleInputs.Diff;

    public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
    {
        // The rule runs where the repository names the code paths and the
        // text paths it keeps apart. A repository that names none has no
        // split to keep.
        if (!context.Settings.IsSet(GitSettings.SplitCodeAndTextCodeKey))
        {
            return Task.FromResult(RuleOutcome.Clean);
        }

        IReadOnlyList<ChangedPath> changed = context.Change.ChangedPaths;
        if (changed.Count is 0)
        {
            return Task.FromResult(RuleOutcome.Clean);
        }

        // A release or dependency-update pull request of a bot (R-012, by
        // branch and title, `Dialects.IsBotExempt`) changes code and text
        // together by design, so the rule does not check it.
        if (Dialects.IsBotExempt(context.Change.Branch, context.Change.PullRequest?.Title))
        {
            return Task.FromResult(RuleOutcome.Clean);
        }

        IReadOnlyList<string> codeGlobs = context.Settings.GetStrings(GitSettings.SplitCodeAndTextCodeKey);
        IReadOnlyList<string> textGlobs = context.Settings.GetStrings(GitSettings.SplitCodeAndTextTextKey);

        List<string> code = [];
        List<ChangedPath> text = [];
        foreach (ChangedPath path in changed)
        {
            SplitClass kind = SplitCodeAndText.ClassOf(path.Path, codeGlobs, textGlobs);
            if (kind is SplitClass.Code)
            {
                code.Add(path.Path);
            }
            else if (kind is SplitClass.Text)
            {
                text.Add(path);
            }
        }

        // A change that touches code only, or text only, is no mix: the
        // split of the repository holds.
        if (code.Count is 0 || text.Count is 0)
        {
            return Task.FromResult(RuleOutcome.Clean);
        }

        List<string> textPaths = [.. text.Select(static path => path.Path)];
        string message =
            $"the change mixes code and text: {PathList.Describe(code)} with {PathList.Describe(textPaths)}; move the text to its own pull request";
        string fix = FixCommand(context.Change.BaseSha, text);
        Finding finding = PathFinding.Create(RuleId, text[0].Path, message, fix);

        return Task.FromResult(new RuleOutcome([finding], [], GitHubUnavailable: null));
    }

    // The fix that moves the text changes out of the change: an added text
    // file leaves the tree, and every other text file goes back to the
    // base. The fix adds a commit and touches no shared ref.
    private static string FixCommand(string baseSha, IReadOnlyList<ChangedPath> text)
    {
        List<string> added = [];
        List<string> others = [];
        foreach (ChangedPath path in text)
        {
            if (path.Status is 'A')
            {
                added.Add(path.Path);
            }
            else
            {
                others.Add(path.Path);
            }
        }

        List<string> parts = [];
        if (added.Count > 0)
        {
            parts.Add("git rm -- " + string.Join(' ', added.Select(static path => ShellQuote.Quote(path))));
        }

        if (others.Count > 0)
        {
            parts.Add("git checkout " + baseSha + " -- " + string.Join(' ', others.Select(static path => ShellQuote.Quote(path))));
        }

        return string.Join(" && ", parts) + " && git commit -m " + ShellQuote.Quote(MoveMessage);
    }
}
