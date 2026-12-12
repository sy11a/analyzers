using System.Globalization;
using System.Text;
using Sy11a.Gate;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.Rules;

// SYG0112: a closing keyword in the text of a pull request names a pull
// request, and GitHub closes that pull request when the change merges
// (case 0010 R-065).
//
// The rule needs the text of the pull request and GitHub: a number names a
// pull request only when GitHub says so, so the rule asks `gh` (R-011). A
// pull request whose base is not the default branch closes nothing on
// merge, so the rule gives the advisory signal `closing-non-default` and
// no finding there (R-067).
internal sealed class ClosingKeywordRule : IGitRule
{
    private const string RuleId = "SYG0112";
    private const string TitleSubject = "title";
    private const string BodySubject = "body";
    private const string NonDefaultKind = "closing-non-default";

    public RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "closing keyword names a pull request",
        FullDescription: null,
        HelpUri: null,
        Why: "GitHub closes a pull request that a closing keyword names when the change merges: #106 closed the open #105",
        Do: "drop the keyword and keep the reference: '#105', not 'fix #105'",
        Not: "do not reword it into another closing keyword");

    public RuleInputs Needs => RuleInputs.PullRequestText | RuleInputs.GitHub;

    public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
    {
        PullRequestText pullRequest = context.Change.PullRequest!;
        IReadOnlyList<ClosingKeywords.ClosingReference> titleReferences =
            WithoutSelf(ClosingKeywords.Find(pullRequest.Title), pullRequest.Number);
        IReadOnlyList<ClosingKeywords.ClosingReference> bodyReferences =
            WithoutSelf(ClosingKeywords.Find(pullRequest.Body), pullRequest.Number);

        if (titleReferences.Count is 0 && bodyReferences.Count is 0)
        {
            return RuleOutcome.Clean;
        }

        if (await IsNonDefaultBaseAsync(context, pullRequest, ct).ConfigureAwait(false))
        {
            return AdvisoryOutcome(BaseRefOf(context, pullRequest), titleReferences, bodyReferences);
        }

        Dictionary<(string? OwnerRepo, int Number), bool> pullRequests = [];
        GitHubAnswer<bool>? unavailable = await ResolvePullRequestsAsync(
            context,
            titleReferences,
            bodyReferences,
            pullRequests,
            ct).ConfigureAwait(false);
        if (unavailable is not null)
        {
            return new RuleOutcome([], [], GitHubUnavailable: unavailable.Reason);
        }

        List<Finding> findings = Findings(pullRequest, titleReferences, bodyReferences, pullRequests);
        return new RuleOutcome(findings, [], GitHubUnavailable: null);
    }

    // The references that name another pull request or issue: GitHub does not
    // close a pull request that names itself, so `closes #106` in #106 is no
    // reference. A reference with a repository is kept: the gate does not
    // know whether it is this repository.
    private static List<ClosingKeywords.ClosingReference> WithoutSelf(
        IReadOnlyList<ClosingKeywords.ClosingReference> references,
        int? ownNumber)
        => [.. references.Where(reference => reference.OwnerRepo is not null || reference.Number != ownNumber)];

    // The pull requests the references name: one question to GitHub per
    // repository and number, and the reason GitHub cannot answer, when it
    // cannot.
    private static async Task<GitHubAnswer<bool>?> ResolvePullRequestsAsync(
        RunContext context,
        IReadOnlyList<ClosingKeywords.ClosingReference> titleReferences,
        IReadOnlyList<ClosingKeywords.ClosingReference> bodyReferences,
        Dictionary<(string? OwnerRepo, int Number), bool> pullRequests,
        CancellationToken ct)
    {
        foreach (ClosingKeywords.ClosingReference reference in titleReferences.Concat(bodyReferences))
        {
            (string? OwnerRepo, int Number) key = (reference.OwnerRepo, reference.Number);
            if (pullRequests.ContainsKey(key))
            {
                continue;
            }

            GitHubAnswer<bool> answer = await context.GitHub
                .IsPullRequestAsync(reference.OwnerRepo, reference.Number, ct)
                .ConfigureAwait(false);
            if (answer.IsUnavailable)
            {
                return answer;
            }

            pullRequests.Add(key, answer.IsFound && answer.Value);
        }

        return null;
    }

    // Whether the pull request is opened against a branch that is not the
    // default branch: GitHub closes nothing on merge there (R-067).
    //
    // The name of the default branch comes from git. A git that cannot
    // answer, that fails, or that only guessed the default branch (no
    // origin/HEAD), leaves the base unknown, and an unknown base
    // counts as the default branch: the rule then asks GitHub, and the
    // finding needs GitHub to say that the number is a pull request.
    private static async Task<bool> IsNonDefaultBaseAsync(
        RunContext context,
        PullRequestText pullRequest,
        CancellationToken ct)
    {
        string? defaultRef = await KnownDefaultRefAsync(context.Git, ct).ConfigureAwait(false);
        if (defaultRef is null)
        {
            return false;
        }

        int slash = defaultRef.IndexOf('/', StringComparison.Ordinal);
        string defaultBranch = slash < 0 ? defaultRef : defaultRef[(slash + 1)..];

        // The pull request names a branch and the default ref names the
        // branch behind the remote: the two are compared as branches.
        if (pullRequest.BaseRef is { Length: > 0 })
        {
            return !string.Equals(pullRequest.BaseRef, defaultBranch, StringComparison.Ordinal);
        }

        // A planned pull request names no branch: the base of the change
        // is the base the caller wrote. Only a base that plainly names
        // another branch is off the default branch. A base the gate cannot
        // place counts as the default, so the finding is not missed.
        string changeBase = context.Change.BaseRef;
        if (changeBase.StartsWith("refs/remotes/", StringComparison.Ordinal))
        {
            changeBase = changeBase["refs/remotes/".Length..];
        }
        else if (changeBase.StartsWith("refs/heads/", StringComparison.Ordinal))
        {
            changeBase = changeBase["refs/heads/".Length..];
        }

        bool isDefault = changeBase.Length is 0
            || changeBase.Any(static character =>
                character is '~' or '^' or '@' or ':' || char.IsWhiteSpace(character))
            || string.Equals(changeBase, "HEAD", StringComparison.Ordinal)
            || changeBase.EndsWith("/HEAD", StringComparison.Ordinal)
            || changeBase.All(static character => Uri.IsHexDigit(character))
            || string.Equals(changeBase, defaultRef, StringComparison.Ordinal)
            || string.Equals(changeBase, defaultBranch, StringComparison.Ordinal)
            || changeBase.EndsWith("/" + defaultBranch, StringComparison.Ordinal);

        return !isDefault;
    }

    // The default branch's remote ref, or null when it is unknown: no git, a
    // git that cannot answer or fails, or a git that only guessed the default
    // branch (no origin/HEAD), which may be another branch than the real one.
    private static async Task<string?> KnownDefaultRefAsync(IGitReader? git, CancellationToken ct)
    {
        if (git is null)
        {
            return null;
        }

        try
        {
            string? defaultRef = await git.DefaultBaseRefAsync(ct).ConfigureAwait(false);
            bool declared = defaultRef is not null && await git.DefaultBaseIsDeclaredAsync(ct).ConfigureAwait(false);
            return declared ? defaultRef : null;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return null;
        }
    }

    // The base the advisory names: the pull request names its own base, and
    // a planned pull request falls back to the base of the change.
    private static string BaseRefOf(RunContext context, PullRequestText pullRequest)
        => pullRequest.BaseRef is { Length: > 0 } ? pullRequest.BaseRef : context.Change.BaseRef;

    // The advisory off the default branch: every reference is a signal,
    // and no question goes to GitHub.
    private static RuleOutcome AdvisoryOutcome(
        string baseRef,
        IReadOnlyList<ClosingKeywords.ClosingReference> titleReferences,
        IReadOnlyList<ClosingKeywords.ClosingReference> bodyReferences)
    {
        List<AdvisorySignal> advisory = [];
        AddAdvisory(advisory, baseRef, TitleSubject, titleReferences);
        AddAdvisory(advisory, baseRef, BodySubject, bodyReferences);
        return new RuleOutcome([], advisory, GitHubUnavailable: null);
    }

    // The signal of one reference: the text of the reference, the place it
    // stands in, and the base that is not the default branch.
    private static void AddAdvisory(
        List<AdvisorySignal> advisory,
        string baseRef,
        string subject,
        IReadOnlyList<ClosingKeywords.ClosingReference> references)
    {
        foreach (ClosingKeywords.ClosingReference reference in references)
        {
            advisory.Add(new AdvisorySignal(
                Kind: NonDefaultKind,
                Path: null,
                Line: reference.Line,
                Message: $"'{reference.Text}' in the {subject} does not close anything: the base '{baseRef}' is not the default branch",
                Detail: null));
        }
    }

    // The findings of the references that name a pull request: the title
    // and the body, with the proposal of the title.
    private static List<Finding> Findings(
        PullRequestText pullRequest,
        IReadOnlyList<ClosingKeywords.ClosingReference> titleReferences,
        IReadOnlyList<ClosingKeywords.ClosingReference> bodyReferences,
        IReadOnlyDictionary<(string? OwnerRepo, int Number), bool> pullRequests)
    {
        bool placeholder = IsTypeKeyword(titleReferences, pullRequests);
        string proposedTitle = placeholder
            ? MessageFinding.PlaceholderTitle
            : ProposedTitle(pullRequest.Title, titleReferences, pullRequests);
        List<Finding> findings = [];
        AddFindings(
            findings,
            pullRequest,
            TitleSubject,
            titleReferences,
            pullRequests,
            proposedTitle,
            placeholder);
        AddFindings(
            findings,
            pullRequest,
            BodySubject,
            bodyReferences,
            pullRequests,
            proposedTitle,
            placeholder);
        return findings;
    }

    // The finding of one reference: the line of the reference, the message
    // that names it, and the fix with its safety. A merged pull request
    // has its text in the changelog, so the fix is the operator's there.
    private static void AddFindings(
        List<Finding> findings,
        PullRequestText pullRequest,
        string subject,
        IReadOnlyList<ClosingKeywords.ClosingReference> references,
        IReadOnlyDictionary<(string? OwnerRepo, int Number), bool> pullRequests,
        string proposedTitle,
        bool placeholder)
    {
        bool merged = MessageFinding.IsMerged(pullRequest.State);
        foreach (ClosingKeywords.ClosingReference reference in references)
        {
            if (!NamesPullRequest(pullRequests, reference))
            {
                continue;
            }

            bool isTitle = subject == TitleSubject;
            string safety = MessageFinding.FixSafety(merged, placeholder && isTitle);
            string fixCommand = isTitle
                ? MessageFinding.PullRequestEdit(
                    pullRequest,
                    "--title " + ShellQuote.Quote(proposedTitle))
                : MessageFinding.PullRequestEdit(pullRequest, "--body-file <file>");
            findings.Add(MessageFinding.Create(
                ruleId: RuleId,
                subject: subject,
                line: reference.Line,
                message: MessageOf(subject, reference, placeholder),
                fixSafety: safety,
                fixCommand: fixCommand,
                fixSharedRef: merged));
        }
    }

    // The message of a finding: the reference the keyword names, and the
    // keyword to drop. A title whose keyword is its type has no title the
    // gate can write, so its message asks for a title instead of naming a
    // keyword to drop.
    private static string MessageOf(
        string subject,
        ClosingKeywords.ClosingReference reference,
        bool placeholder)
    {
        string referenceText = ReferenceText(reference);
        if (subject == TitleSubject && placeholder)
        {
            return $"the title closes pull request {referenceText} on merge: write a title without the keyword";
        }

        return $"the {subject} closes pull request {referenceText} on merge: drop the keyword '{reference.Keyword}'";
    }

    // Whether the keyword of the title is the type of the title: the
    // reference starts the title and names a pull request, so the keyword
    // is dropped and the title loses its type.
    private static bool IsTypeKeyword(
        IReadOnlyList<ClosingKeywords.ClosingReference> references,
        IReadOnlyDictionary<(string? OwnerRepo, int Number), bool> pullRequests)
    {
        foreach (ClosingKeywords.ClosingReference reference in references)
        {
            if (reference.Index is not 0)
            {
                continue;
            }

            if (NamesPullRequest(pullRequests, reference))
            {
                return true;
            }
        }

        return false;
    }

    // The title the gate proposes: the keyword of a reference that names a
    // pull request is dropped and the reference is kept, and the keyword of
    // a reference that names an issue stays, because GitHub closes nothing
    // there.
    //
    // The place of the keyword is the place of the reference itself: the
    // text of the title says where the keyword stands, so a title that
    // holds the same words twice is rewritten where the keyword was found.
    private static string ProposedTitle(
        string title,
        IReadOnlyList<ClosingKeywords.ClosingReference> references,
        IReadOnlyDictionary<(string? OwnerRepo, int Number), bool> pullRequests)
    {
        StringBuilder proposed = new(title.Length);
        int cursor = 0;
        foreach (ClosingKeywords.ClosingReference reference in references)
        {
            int index = reference.Index;
            if (index < cursor || !StandsAt(title, reference, index))
            {
                continue;
            }

            proposed.Append(title, cursor, index - cursor);
            if (NamesPullRequest(pullRequests, reference))
            {
                proposed.Append(ReferenceText(reference));
            }
            else
            {
                proposed.Append(reference.Text);
            }

            cursor = index + reference.Text.Length;
        }

        proposed.Append(title, cursor, title.Length - cursor);
        return proposed.ToString();
    }

    // Whether GitHub said that the reference names a pull request.
    private static bool NamesPullRequest(
        IReadOnlyDictionary<(string? OwnerRepo, int Number), bool> pullRequests,
        ClosingKeywords.ClosingReference reference)
        => pullRequests.TryGetValue((reference.OwnerRepo, reference.Number), out bool isPullRequest) && isPullRequest;

    // Whether the reference stands where it says it stands: the title
    // holds the text of the reference at that place.
    private static bool StandsAt(string title, ClosingKeywords.ClosingReference reference, int index)
    {
        if (index < 0 || index + reference.Text.Length > title.Length)
        {
            return false;
        }

        return string.CompareOrdinal(title, index, reference.Text, 0, reference.Text.Length) is 0;
    }

    // The reference as the text shows it: the repository and the number,
    // or the number alone.
    private static string ReferenceText(ClosingKeywords.ClosingReference reference)
    {
        string number = reference.Number.ToString(CultureInfo.InvariantCulture);
        return reference.OwnerRepo is { } ownerRepo
            ? ownerRepo + "#" + number
            : "#" + number;
    }
}
