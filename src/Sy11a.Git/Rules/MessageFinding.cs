using System.Globalization;
using Sy11a.Gate;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.Rules;

// The one construction of a finding about a message (case 0010 R-002,
// R-003): a title, a body, a branch or a commit message.
//
// A message is not a file: the finding has no path, and it sits on the
// line of the message it is about, with the fix and its safety in the
// details. Every rule that reports on a message builds its finding here,
// so the shape of the finding is the same everywhere.
internal static class MessageFinding
{
    // The subject of a finding about a title: a title is not a file, so the
    // report locates the finding in the text of the title.
    private const string TitleSubject = "title";

    // The finding of a message: the rule that found it, the subject the
    // message is known by, the line of the message, the text of the
    // finding, and the fix with the safety that tells the writer whether
    // the fix is his or the operator's.
    public static Finding Create(
        string ruleId,
        string subject,
        int line,
        string message,
        string fixSafety,
        string fixCommand,
        bool fixSharedRef)
    {
        return new Finding(
            RuleId: ruleId,
            Level: "error",
            Message: message,
            Path: string.Empty,
            StartLine: line,
            StartColumn: 1,
            EndLine: line,
            EndColumn: 1,
            Projects: [],
            TargetFrameworks: [],
            Details: new FindingDetails(
                Subject: subject,
                FixSafety: fixSafety,
                FixCommand: fixCommand,
                FixSharedRef: fixSharedRef));
    }

    // The title the gate cannot write: the type and the subject of a title
    // are choices of the writer, so a proposal that cannot keep the
    // writer's own words carries this placeholder.
    public const string PlaceholderTitle = "<type>: <subject>";

    // The safety of a fix: a fix on a shared ref is the operator's (R-032),
    // and so is a fix whose text carries a placeholder (`<type>`, `<NNN>`,
    // `<subject>`) the writer must fill in. Applied as it stands, such a
    // fix would set the literal placeholder (operator ruling 2026-11-08).
    public static string FixSafety(bool sharedRef, bool placeholder)
        => sharedRef || placeholder ? "needs-operator" : "safe";

    public static bool IsMerged(string? state)
        => state is not null && string.Equals(state, "MERGED", StringComparison.OrdinalIgnoreCase);

    // The finding of a title that is wrong: the title itself, the line 1
    // of it, and the fix with its safety. The fix rewrites the title of a
    // pull request, which is safe before the merge (R-032): a merged pull
    // request has its title in the changelog, so the rewrite is the
    // operator's.
    //
    // The title is quoted for the shell: a title holds quotes, dollars and
    // backticks, and the command must not run what the title holds when
    // the writer pastes it.
    public static Finding Title(
        string ruleId,
        PullRequestText pullRequest,
        string message,
        string proposedTitle,
        bool placeholder = false)
    {
        bool merged = IsMerged(pullRequest.State);
        return Create(
            ruleId: ruleId,
            subject: TitleSubject,
            line: 1,
            message: message,
            fixSafety: FixSafety(merged, placeholder),
            fixCommand: PullRequestEdit(pullRequest, "--title " + ShellQuote.Quote(proposedTitle)),
            fixSharedRef: merged);
    }

    // The command that changes a pull request: `gh pr edit <N>` when the
    // pull request exists and has its number, `gh pr create` when the text
    // is the plan of a pull request that does not exist yet.
    //
    // The arguments are what the command changes: `--title <text>`,
    // `--body-file <file>`. The text a writer wrote is quoted for the
    // shell by the caller.
    public static string PullRequestEdit(PullRequestText pullRequest, string arguments)
    {
        return pullRequest.Number is { } number
            ? $"gh pr edit {number.ToString(CultureInfo.InvariantCulture)} {arguments}"
            : $"gh pr create {arguments}";
    }
}
