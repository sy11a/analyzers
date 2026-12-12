using System.Globalization;
using System.Text;
using Sy11a.Gate;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.Rules;

internal sealed class AttributionRule : IGitRule
{
    private const string RuleId = "SYG0108";

    public RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "AI attribution",
        FullDescription: null,
        HelpUri: null,
        Why: "the operator's rule, no AI attribution in any git artifact",
        Do: "delete the line",
        Not: "do not reword it into prose that names the tool");

    public RuleInputs Needs => RuleInputs.Commits;

    public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
    {
        PullRequestText? pullRequest = context.Change.PullRequest;
        if (Dialects.IsBotExempt(context.Change.Branch, pullRequest?.Title))
        {
            return RuleOutcome.Clean;
        }

        List<Finding> findings = [.. await CommitFindingsAsync(context, ct).ConfigureAwait(false)];
        if (pullRequest is not null)
        {
            findings.AddRange(PullRequestFindings(pullRequest));
        }

        return new RuleOutcome(findings, [], GitHubUnavailable: null);
    }

    private static async Task<IReadOnlyList<Finding>> CommitFindingsAsync(
        RunContext context,
        CancellationToken ct)
    {
        List<Finding> findings = [];
        foreach (GitCommit commit in context.Change.Commits)
        {
            IReadOnlyList<int> lines = Attribution.Lines(commit.Message);
            if (lines.Count is 0)
            {
                continue;
            }

            bool pushed = await PushedCommits.IsPushedAsync(context, commit.Sha, ct).ConfigureAwait(false);
            string shortSha = PushedCommits.ShortSha(commit.Sha);
            string command = CommitFixCommand(commit.Sha, lines);
            string message = $"the commit message has AI attribution: reword {shortSha}, delete the line";
            foreach (int line in lines)
            {
                findings.Add(MessageFinding.Create(
                    ruleId: RuleId,
                    subject: "commit:" + commit.Sha,
                    line: line,
                    message: message,
                    fixSafety: pushed ? "needs-operator" : "safe",
                    fixCommand: command,
                    fixSharedRef: pushed));
            }
        }

        return findings;
    }

    // The command that removes the attribution lines of a commit message
    // without an editor an agent would have to drive: the sequence editor
    // turns the `pick` of the commit into `reword`, and the message editor
    // deletes the lines by number (the message file starts with the
    // message, so the numbers are those of the finding). `sed -i` takes
    // every `-e` against the original line numbers.
    private static string CommitFixCommand(string sha, IReadOnlyList<int> lines)
    {
        string shortSha = PushedCommits.ShortSha(sha);
        string sequenceEditor = $"sed -i -E 's/^(pick|p) {shortSha}/reword {shortSha}/'";
        StringBuilder messageEditor = new("sed -i");
        foreach (int line in lines)
        {
            _ = messageEditor.Append(CultureInfo.InvariantCulture, $" -e {line}d");
        }

        return $"GIT_SEQUENCE_EDITOR={ShellQuote.Quote(sequenceEditor)} "
            + $"GIT_EDITOR={ShellQuote.Quote(messageEditor.ToString())} "
            + $"git rebase -i {sha}~1";
    }

    private static IReadOnlyList<Finding> PullRequestFindings(PullRequestText pullRequest)
    {
        List<Finding> findings = [];
        bool merged = MessageFinding.IsMerged(pullRequest.State);

        // The fix of the title is the title without its attribution. A
        // title that is nothing but attribution leaves nothing behind,
        // and a title that keeps only its type leaves no subject: the
        // gate cannot write the title of the writer, so the proposal is
        // a placeholder and the fix is the operator's.
        string proposed = Attribution.Strip(pullRequest.Title);
        bool exact = IsExactTitle(proposed);
        string title = exact ? proposed : MessageFinding.PlaceholderTitle;
        string titleSafety = MessageFinding.FixSafety(merged, placeholder: !exact);
        string bodySafety = MessageFinding.FixSafety(merged, placeholder: false);
        string titleMessage = exact
            ? "the pull request title has AI attribution: remove it from the title"
            : "the pull request title has AI attribution: write a title without it";

        foreach (int line in Attribution.Lines(pullRequest.Title))
        {
            findings.Add(MessageFinding.Create(
                ruleId: RuleId,
                subject: "title",
                line: line,
                message: titleMessage,
                fixSafety: titleSafety,
                fixCommand: MessageFinding.PullRequestEdit(
                    pullRequest,
                    "--title " + ShellQuote.Quote(title)),
                fixSharedRef: merged));
        }

        foreach (int line in Attribution.Lines(pullRequest.Body))
        {
            findings.Add(MessageFinding.Create(
                ruleId: RuleId,
                subject: "body",
                line: line,
                message: "the pull request body has AI attribution: delete the line",
                fixSafety: bodySafety,
                fixCommand: MessageFinding.PullRequestEdit(pullRequest, "--body-file <file>"),
                fixSharedRef: merged));
        }

        return findings;
    }

    // A title is exact when it holds a subject to write: it is not
    // empty, and when it holds a colon, the text behind the first
    // colon is not blank. A title that keeps only its type, `feat:`, is
    // not a title the gate can propose.
    private static bool IsExactTitle(string proposed)
    {
        if (proposed.Length is 0)
        {
            return false;
        }

        int colon = ColonOutsideScope(proposed);
        return colon < 0 || !string.IsNullOrWhiteSpace(proposed[(colon + 1)..]);
    }

    // The first colon that is not inside the parentheses of a scope: a
    // scope may hold a colon (`feat(a:b): x`), and that colon ends no
    // type.
    private static int ColonOutsideScope(string title)
    {
        int depth = 0;
        for (int i = 0; i < title.Length; i++)
        {
            depth += title[i] switch
            {
                '(' => 1,
                ')' when depth > 0 => -1,
                _ => 0,
            };
            if (title[i] is ':' && depth is 0)
            {
                return i;
            }
        }

        return -1;
    }
}
