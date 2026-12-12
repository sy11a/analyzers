using System.Globalization;
using System.Text.RegularExpressions;
using Sy11a.Gate;
using Sy11a.Git.Inputs;
using Sy11a.Git.Settings;

namespace Sy11a.Git.Rules;

// SYG0102: the title of the pull request does not match the dialect of the
// repository (case 0010 R-030, R-031, R-032).
//
// The rule needs the text of the pull request: the title is in it. A bot's
// pull request is exempt (R-012). Under the backlog dialect the key of the
// branch and the keys of the title are an advisory signal and not a
// finding: the corpus audit found 21 such pull requests, all legitimate
// stacked or carry pull requests (R-031).
internal sealed partial class TitleRule : IGitRule
{
    private const string RuleId = "SYG0102";

    // The two forms the dialects ask for (R-030, R-031).
    private static readonly string _conventionalForm =
        $"`type(scope)!: subject` (the type one of {Dialects.ConventionalTypesText}; the scope and the `!` optional; the subject not empty)";
    private const string BacklogForm =
        "`BL-NNN: subject` (the NNN a backlog key; several keys separated by `+` or `,`; spaces around them are optional)";

    // The placeholders of a proposal: the type and the subject of a title
    // and the key of a backlog title are choices the gate cannot make, so
    // the command carries a placeholder where the writer fills them in.
    private const string TypePlaceholder = "<type>";
    private const string SubjectPlaceholder = "<subject>";
    private const string KeyPlaceholder = "<NNN>";

    // The header of a title: the type, the scope and the breaking mark,
    // before the colon.
    [GeneratedRegex(@"\A(?<type>[a-z]+)(?:\((?<scope>[^()]*)\))?(?<bang>!)?\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HeaderPattern { get; }

    public RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "pull request title does not match the dialect",
        FullDescription: null,
        HelpUri: null,
        Why: "the title becomes the subject of the squash commit and the line of the changelog, and the corpus audit of 28 repositories and 1,849 pull requests (case 0010) found the titles of the fleet in no single shape",
        Do: "write the title as the dialect asks: `type(scope)!: subject` under `conventional`, `BL-NNN: subject` under `backlog`",
        Not: "do not rewrite the title of a merged pull request: the changelog is written, and the fix is safe before the merge only");

    public RuleInputs Needs => RuleInputs.PullRequestText;

    public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
    {
        PullRequestText pullRequest = context.Change.PullRequest!;
        string title = pullRequest.Title;

        if (Dialects.IsBotExempt(context.Change.Branch, title))
        {
            return Task.FromResult(RuleOutcome.Clean);
        }

        return Task.FromResult(context.Dialect == GitSettings.BacklogDialect
            ? BacklogOutcome(context, pullRequest)
            : ConventionalOutcome(pullRequest));
    }

    // The conventional title: `type(scope)!: subject`, the type one the
    // dialect allows (R-030).
    private static RuleOutcome ConventionalOutcome(PullRequestText pullRequest)
    {
        string title = pullRequest.Title;
        if (Dialects.IsConventionalTitle(title))
        {
            return RuleOutcome.Clean;
        }

        string message = $"the title {Shown(title)} is not a conventional title: it must be {_conventionalForm}";
        string proposed = ProposedConventionalTitle(title);
        return FindingOutcome(pullRequest, message, proposed);
    }

    // The backlog title: `BL-NNN: subject` (R-031). A title that matches
    // and a branch that names another key is the advisory signal, not a
    // finding.
    private static RuleOutcome BacklogOutcome(RunContext context, PullRequestText pullRequest)
    {
        string title = pullRequest.Title;
        IReadOnlyList<int>? keys = Dialects.BacklogTitleKeys(title);
        if (keys is null)
        {
            string message = $"the title {Shown(title)} is not a backlog title: it must be {BacklogForm}";
            string proposed = ProposedBacklogTitle(title, context.Change.Branch);
            return FindingOutcome(pullRequest, message, proposed);
        }

        return MismatchOutcome(context.Change.Branch, keys);
    }

    // The advisory signal of a backlog branch whose key is not among the
    // keys of the title (R-031).
    private static RuleOutcome MismatchOutcome(string? branch, IReadOnlyList<int> titleKeys)
    {
        if (branch is null)
        {
            return RuleOutcome.Clean;
        }

        int? branchKey = Dialects.BacklogBranchKey(branch);
        if (branchKey is not { } key || titleKeys.Contains(key))
        {
            return RuleOutcome.Clean;
        }

        string message =
            $"the key {key.ToString(CultureInfo.InvariantCulture)} of the branch is not among the keys of the title ({KeysOf(titleKeys)})";
        AdvisorySignal signal = new(Kind: "key-mismatch", Path: null, Line: 1, Message: message, Detail: null);
        return new RuleOutcome([], [signal], GitHubUnavailable: null);
    }

    // The finding of a title that does not match the dialect: the title
    // itself, the line 1 of it, and the fix with its safety. The fix
    // rewrites the title of a pull request, which is safe before the merge
    // (R-032): a merged pull request has its title in the changelog, so
    // the rewrite is the operator's.
    //
    // A proposal that carries a placeholder the title did not have (`<type>`,
    // `<subject>`, `<NNN>`) is the operator's to apply (R-003).
    private static RuleOutcome FindingOutcome(PullRequestText pullRequest, string message, string proposedTitle)
    {
        bool placeholder = CarriesPlaceholder(proposedTitle, pullRequest.Title);
        Finding finding = MessageFinding.Title(RuleId, pullRequest, message, proposedTitle, placeholder);

        return new RuleOutcome([finding], [], GitHubUnavailable: null);
    }

    // Whether the proposal holds a placeholder that the title itself did
    // not hold.
    private static bool CarriesPlaceholder(string proposedTitle, string title)
    {
        string[] placeholders = [TypePlaceholder, SubjectPlaceholder, KeyPlaceholder];
        return placeholders.Any(placeholder =>
            proposedTitle.Contains(placeholder, StringComparison.Ordinal)
            && !title.Contains(placeholder, StringComparison.Ordinal));
    }

    // The title a conventional pull request should have: the type the
    // title already names when that type is one the dialect allows, else
    // the placeholder of the type, the scope and the breaking mark the
    // title already carries, and the subject the title already carries.
    private static string ProposedConventionalTitle(string title)
    {
        TitleParts parts = Split(title);
        Match match = HeaderPattern.Match(parts.Header);

        string type = TypePlaceholder;
        string scope = string.Empty;
        string bang = string.Empty;
        if (match.Success)
        {
            string named = match.Groups["type"].Value;
            if (Dialects.ConventionalTypes.Contains(named, StringComparer.Ordinal))
            {
                type = named;
            }

            string namedScope = match.Groups["scope"].Value;
            if (IsValidScope(namedScope))
            {
                scope = namedScope;
            }

            bang = match.Groups["bang"].Value;
        }

        string subject = parts.Subject is { Length: > 0 } ? parts.Subject : SubjectPlaceholder;
        string scopeText = scope is { Length: > 0 } ? "(" + scope + ")" : string.Empty;
        return type + scopeText + bang + ": " + subject;
    }

    // The title a backlog pull request should have: the key the title
    // already names, else the key of the branch, else the placeholder of
    // the key, and the subject the title already carries.
    private static string ProposedBacklogTitle(string title, string? branch)
    {
        int? key = KeyOfTitle(title) ?? (branch is null ? null : Dialects.BacklogBranchKey(branch));
        string keyText = key is { } number
            ? number.ToString(CultureInfo.InvariantCulture)
            : KeyPlaceholder;

        string subject = SubjectOfBacklogTitle(title);
        return "BL-" + keyText + ": " + subject;
    }

    // The parts of a title: the header before the colon and the subject
    // behind it. A title without a colon is a subject of its own.
    private static TitleParts Split(string title)
    {
        int colon = title.IndexOf(": ", StringComparison.Ordinal);
        int width = 2;
        if (colon < 0)
        {
            colon = title.IndexOf(':', StringComparison.Ordinal);
            width = 1;
        }

        if (colon < 0)
        {
            return new TitleParts(string.Empty, title.Trim());
        }

        return new TitleParts(title[..colon].Trim(), title[(colon + width)..].Trim());
    }

    // Whether a scope is one the dialect allows: a comma list of names,
    // and a name holds no white space (R-030).
    private static bool IsValidScope(string scope)
    {
        foreach (string name in scope.Split(','))
        {
            string trimmed = name.Trim();
            if (trimmed is { Length: 0 } || trimmed.Any(static character => char.IsWhiteSpace(character)))
            {
                return false;
            }
        }

        return true;
    }

    // The subject of a title that is not a backlog title: the text behind
    // the colon, else the text behind the key the title names.
    private static string SubjectOfBacklogTitle(string title)
    {
        int colon = title.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            string subject = title[(colon + 1)..].Trim();
            if (subject is { Length: > 0 })
            {
                return subject;
            }
        }

        (int start, int length) = KeyPlace(title);
        if (length is > 0)
        {
            string rest = title[(start + length)..].TrimStart('-', '_', ' ').Trim();
            if (rest is { Length: > 0 })
            {
                return rest;
            }
        }

        return title.Trim();
    }

    // The place of the key a title names: the index of the digits behind
    // the first `BL-`, and how many digits there are (R-031).
    private static (int Start, int Length) KeyPlace(string title)
    {
        int index = title.IndexOf("BL-", StringComparison.Ordinal);
        if (index < 0)
        {
            return (0, 0);
        }

        int start = index + 3;
        int end = start;
        while (end < title.Length && title[end] is >= '0' and <= '9')
        {
            end++;
        }

        return (start, end - start);
    }

    // The key a title names, wherever it stands: the digits of the first
    // `BL-NNN`, even when the title is no backlog title.
    private static int? KeyOfTitle(string title)
    {
        (int start, int length) = KeyPlace(title);
        if (length is 0)
        {
            return null;
        }

        return int.TryParse(
            title[start..(start + length)],
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out int key)
            ? key
            : null;
    }

    // The keys of a title as the message shows them.
    private static string KeysOf(IReadOnlyList<int> keys)
    {
        List<string> texts = [];
        foreach (int key in keys)
        {
            texts.Add(key.ToString(CultureInfo.InvariantCulture));
        }

        return string.Join(", ", texts);
    }

    // The title as the message shows it: in backticks, with a backtick of
    // the title itself turned into a quote, so that the message stays
    // readable.
    private static string Shown(string title)
        => "`" + title.Replace('`', '\'') + "`";

    // The parts of a title: its header and its subject.
    private readonly record struct TitleParts(string Header, string Subject);
}
