using Sy11a.Gate;
using Sy11a.Git.Inputs;
using Sy11a.Git.Settings;

namespace Sy11a.Git.Rules;

// SYG0107: a merge or a fixup commit in a squash-only repository (case
// 0010 R-060).
//
// A squash-only repository keeps one commit per pull request: its
// history is the history of the pull requests, not the history of the
// branch that wrote them. A merge commit brings the commits of the base
// along with it, and a `fixup!` commit is a fold the writer meant to
// make and did not.
//
// The fix of both is a rebase: a rebase of the branch onto its base
// drops the commits of the base that the merge brought in, and an
// autosquash rebase folds the fixup into the commit it names.
//
// The fix rewrites the range of the pull request, not the commit that
// fired: a rebase of the range replays every commit of it, and an
// autosquash rebase rewrites the commit the fixup names, which may be
// an earlier commit of the range. The safety of the fix is therefore
// the safety of the range: it is safe only while no commit of the range
// is pushed.
//
// The rule is not bot-exempt (R-012): a bot writes no merge commit and
// no fixup commit.
internal sealed class SquashOnlyRule : IGitRule
{
    private const string RuleId = "SYG0107";

    // The prefixes of a fixup commit: the subject of the commit names
    // the commit it folds into.
    private static readonly string[] _fixupPrefixes = ["fixup!", "squash!", "amend!"];

    public RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "a merge or fixup commit in a squash-only repository",
        FullDescription: null,
        HelpUri: null,
        Why: "a squash-only repository keeps one commit per pull request: this repository's only merge commits are #1 to #3, from before squash-only, and a fixup! commit left in the range is a fold the writer meant to make",
        Do: "rebase the branch onto its base and fold fixup! commits with --autosquash",
        Not: "do not merge the base branch into the branch to update it");

    public RuleInputs Needs => RuleInputs.Commits;

    public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
    {
        // A repository that is not squash-only keeps the history it
        // wants, and the rule has nothing to say about it.
        if (context.Settings.GetBool(GitSettings.SquashOnlyKey) is not true)
        {
            return RuleOutcome.Clean;
        }

        IReadOnlyList<GitCommit> commits = context.Change.Commits;

        // The pushed state of the range: the fix rewrites the whole
        // range, so the range decides the safety of every finding. The
        // reader of Git is asked once, the first time a finding needs
        // the answer.
        PushedRange pushedRange = new(context, ct);

        // The rebase that folds a fixup folds every fixup of the range,
        // so a range that holds a fixup gives every finding of the
        // range the same command: one command fixes the merge and the
        // fixup.
        bool rangeHasFixup = HasFixup(commits);

        List<Finding> findings = [];
        foreach (GitCommit commit in commits)
        {
            Finding? finding = await FindingForAsync(context, commit, rangeHasFixup, pushedRange).ConfigureAwait(false);
            if (finding is not null)
            {
                findings.Add(finding);
            }
        }

        return new RuleOutcome(findings, [], GitHubUnavailable: null);
    }

    // The finding of one commit: a merge first, a fixup second. A
    // commit that is neither has no finding, and the state of the range
    // is not asked for.
    private static async Task<Finding?> FindingForAsync(
        RunContext context,
        GitCommit commit,
        bool rangeHasFixup,
        PushedRange pushedRange)
    {
        bool merge = commit.Parents.Count > 1;
        string? prefix = merge ? null : FixupPrefix(commit.Message);
        if (!merge && prefix is null)
        {
            return null;
        }

        string shortSha = PushedCommits.ShortSha(commit.Sha);
        string baseRef = context.Change.BaseRef;
        string message = merge
            ? $"{shortSha} is a merge commit: rebase the branch onto {baseRef} instead of merging"
            : $"{shortSha} is a {prefix} commit: fold it into its target with an autosquash rebase";

        // The rebase of a range that holds a fixup folds the fixups of
        // the range, so it is the command of every finding of the range:
        // one command fixes the merge and the fixup. A range that holds
        // no fixup is fixed by a plain rebase of the branch onto its
        // base.
        string command = rangeHasFixup || !merge
            ? AutosquashCommand(baseRef)
            : "git rebase " + ShellQuote.Quote(baseRef);

        bool rangePushed = await pushedRange.IsPushedAsync().ConfigureAwait(false);
        return CommitFinding(commit, message, command, rangePushed);
    }

    // The finding of one commit: the subject of the commit, the line 1
    // of its message, the text of the finding and the fix with the
    // safety that tells whether the writer may run the fix or the
    // operator must.
    //
    // The safety is the safety of the range: the fix rewrites the whole
    // range, so a range that holds a pushed commit is the operator's.
    private static Finding CommitFinding(GitCommit commit, string message, string command, bool rangePushed)
    {
        return MessageFinding.Create(
            ruleId: RuleId,
            subject: "commit:" + commit.Sha,
            line: 1,
            message: message,
            fixSafety: rangePushed ? "needs-operator" : "safe",
            fixCommand: command,
            fixSharedRef: rangePushed);
    }

    // The command that folds the fixups of the range: an autosquash
    // rebase onto the base of the branch. The editor is `:` so the todo
    // is taken as it is: an agent runs the command without driving an
    // editor, and a human runs it the same way.
    private static string AutosquashCommand(string baseRef)
        => "GIT_SEQUENCE_EDITOR=: git rebase -i --autosquash " + ShellQuote.Quote(baseRef);

    // Whether the range holds a fixup commit: a commit that is not a
    // merge and whose subject starts with `fixup!`, `squash!` or
    // `amend!`. A merge is a merge, whatever its subject says.
    private static bool HasFixup(IReadOnlyList<GitCommit> commits)
    {
        foreach (GitCommit commit in commits)
        {
            if (commit.Parents.Count > 1)
            {
                continue;
            }

            if (FixupPrefix(commit.Message) is not null)
            {
                return true;
            }
        }

        return false;
    }

    // The prefix of a fixup commit: the first line of the message
    // starts with `fixup!`, `squash!` or `amend!`. A leading space or
    // a prefix on the second line is no prefix.
    private static string? FixupPrefix(string message)
    {
        string firstLine = FirstLine(message);
        foreach (string prefix in _fixupPrefixes)
        {
            if (firstLine.StartsWith(prefix, StringComparison.Ordinal))
            {
                return prefix;
            }
        }

        return null;
    }

    // The first line of a message: the subject, without the carriage
    // return a writer on another platform leaves at its end.
    private static string FirstLine(string message)
    {
        int newline = message.IndexOf('\n', StringComparison.Ordinal);
        string firstLine = newline < 0 ? message : message[..newline];
        return firstLine.EndsWith('\r', StringComparison.Ordinal) ? firstLine[..^1] : firstLine;
    }

    // The pushed state of the range of the change: the fix of a merge
    // and the fix of a fixup are both a rebase of the whole range, so
    // the range decides whether the fix is safe.
    //
    // The fact is read once per run: the first finding that needs it
    // asks the reader of Git, and the answer is kept for the findings
    // that follow. The commits are walked from the oldest, and the walk
    // stops at the first pushed commit it finds: one pushed commit is
    // enough to make the fix the operator's.
    //
    // A reader that is not there, or a reader that fails, counts as
    // pushed: the gate does not touch a shared ref it cannot see.
    private sealed class PushedRange
    {
        private readonly RunContext _context;
        private readonly CancellationToken _ct;
        private bool? _pushed;

        public PushedRange(RunContext context, CancellationToken ct)
        {
            _context = context;
            _ct = ct;
        }

        // Whether a commit of the range is pushed.
        public async Task<bool> IsPushedAsync()
        {
            if (_pushed is { } pushed)
            {
                return pushed;
            }

            bool read = await ReadAsync().ConfigureAwait(false);
            _pushed = read;
            return read;
        }

        private async Task<bool> ReadAsync()
        {
            foreach (GitCommit commit in _context.Change.Commits)
            {
                if (await PushedCommits.IsPushedAsync(_context, commit.Sha, _ct).ConfigureAwait(false))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
