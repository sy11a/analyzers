using System.Globalization;
using System.Text;
using Sy11a.Gate;
using Sy11a.Git.Settings;

namespace Sy11a.Git.Rules;

// SYG0101: the name of the branch does not match the dialect of the
// repository (case 0010 R-030, R-031, R-032).
//
// The rule needs the branch of the change: the dialect comes from the
// settings of the head commit, and the pushed state of the branch decides
// whether the fix is safe (R-032). A bot's pull request is exempt (R-012).
internal sealed class BranchNameRule : IGitRule
{
    private const string RuleId = "SYG0101";

    // The subject of a finding about a branch: a branch is not a file, so
    // the report locates the finding in the name of the branch.
    private const string Subject = "branch";

    private const string BacklogPrefix = "bl/";

    // The two forms the dialects ask for (R-030, R-031).
    private static readonly string _conventionalForm =
        $"`<type>/<slug>` (the type one of {Dialects.ConventionalBranchPrefixesText}; the slug a lowercase name)";
    private const string BacklogForm =
        "`bl/<NNN>-<slug>` (the NNN a backlog key; the slug a lowercase name)";

    // The placeholders of a proposal: the type of a branch and the key of a
    // backlog branch are choices the gate cannot make, so the command
    // carries a placeholder where the writer fills them in.
    private const string TypePlaceholder = "<type>";
    private const string KeyPlaceholder = "<NNN>";

    // The slug a proposal falls back to when the name of the branch holds
    // nothing to build one from.
    private const string FallbackSlug = "branch";

    public RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "branch name does not match the dialect",
        FullDescription: null,
        HelpUri: null,
        Why: "the corpus audit of 28 repositories and 1,849 pull requests (case 0010) read the branches of the fleet and found them in more than one shape, with no rule that held them to one",
        Do: "rename the branch to the form of the dialect: `type/slug` under `conventional`, `bl/NNN-slug` under `backlog`",
        Not: "do not rename a branch that is already pushed on your own: the ref is shared, and the fix is then the operator's");

    public RuleInputs Needs => RuleInputs.Branch;

    public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
    {
        // The runner skips a rule that needs the branch when the run has
        // none (a detached HEAD with no --branch and no --pr); a direct
        // call without a branch is clean all the same.
        if (context.Change.Branch is not { } branch)
        {
            return Task.FromResult(RuleOutcome.Clean);
        }

        if (Dialects.IsBotExempt(branch, context.Change.PullRequest?.Title))
        {
            return Task.FromResult(RuleOutcome.Clean);
        }

        return Task.FromResult(context.Dialect == GitSettings.BacklogDialect
            ? BacklogOutcome(context, branch)
            : ConventionalOutcome(context, branch));
    }

    // The conventional branch: `<prefix>/<slug>`, the prefix one the
    // dialect allows (R-030).
    private static RuleOutcome ConventionalOutcome(RunContext context, string branch)
    {
        if (Dialects.IsConventionalBranch(branch))
        {
            return RuleOutcome.Clean;
        }

        string message = $"the branch `{branch}` is not a conventional branch: it must be {_conventionalForm}";
        (string proposed, bool placeholder) = ProposedConventionalBranch(branch);
        return FindingOutcome(context, message, RenameCommand(branch, proposed), placeholder);
    }

    // The backlog branch: `bl/<key>-<slug>` (R-031).
    private static RuleOutcome BacklogOutcome(RunContext context, string branch)
    {
        if (Dialects.BacklogBranchKey(branch) is not null)
        {
            return RuleOutcome.Clean;
        }

        string message = $"the branch `{branch}` is not a backlog branch: it must be {BacklogForm}";
        (string proposed, bool placeholder) = ProposedBacklogBranch(branch, context.Change.PullRequest?.Title);
        return FindingOutcome(context, message, RenameCommand(branch, proposed), placeholder);
    }

    // The finding of a branch name that does not match the dialect: the
    // name of the branch, the line 1 of it, and the fix with its safety.
    //
    // The fix renames the branch, so it is safe only while the branch has
    // never been pushed; a pushed branch is the operator's (R-032). A
    // proposal that carries a placeholder is the operator's as well.
    private static RuleOutcome FindingOutcome(RunContext context, string message, string fixCommand, bool placeholder)
    {
        bool pushed = context.BranchPushed;
        Finding finding = MessageFinding.Create(
            ruleId: RuleId,
            subject: Subject,
            line: 1,
            message: message,
            fixSafety: MessageFinding.FixSafety(pushed, placeholder),
            fixCommand: fixCommand,
            fixSharedRef: pushed);

        return new RuleOutcome([finding], [], GitHubUnavailable: null);
    }

    // The command that renames the branch.
    //
    // Both names are quoted for the shell: a name of a branch holds
    // whatever the writer wrote, and the command must not run what the
    // name holds when the writer pastes it.
    private static string RenameCommand(string branch, string proposed)
        => $"git branch -m {ShellQuote.Quote(branch)} {ShellQuote.Quote(proposed)}";

    // The name a conventional branch should have: the prefix the branch
    // already holds when that prefix is one the dialect allows, else the
    // placeholder of the type, and a slug built from the name of the
    // branch.
    // The flag says that the name carries the placeholder of the type.
    private static (string Name, bool Placeholder) ProposedConventionalBranch(string branch)
    {
        string? prefix = PrefixOf(branch);
        return ((prefix ?? TypePlaceholder) + "/" + ConventionalSlug(branch), prefix is null);
    }

    // The name a backlog branch should have: the key the branch names, else
    // the key of the title, else the placeholder of the key, and a slug
    // built from the name of the branch.
    // The flag says that the name carries the placeholder of the key.
    private static (string Name, bool Placeholder) ProposedBacklogBranch(string branch, string? title)
    {
        int? key = KeyOfBranch(branch) ?? FirstKeyOfTitle(title);
        string keyText = key is { } number
            ? number.ToString(CultureInfo.InvariantCulture)
            : KeyPlaceholder;

        return ("bl/" + keyText + "-" + BacklogSlug(branch), key is null);
    }

    // The prefix of a branch, when the branch holds one the dialect
    // allows: the branch keeps the prefix it has, so the fix does not
    // change what the branch says.
    private static string? PrefixOf(string branch)
    {
        int slash = branch.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0)
        {
            return null;
        }

        string prefix = branch[..slash];
        return Dialects.IsConventionalBranchPrefix(prefix) ? prefix : null;
    }

    // The slug a conventional branch should have: the name of the branch
    // without its prefix, cleaned up.
    private static string ConventionalSlug(string branch)
    {
        int slash = branch.IndexOf('/', StringComparison.Ordinal);
        string rest = slash < 0 ? branch : branch[(slash + 1)..];
        string slug = SlugOf(rest);
        if (slug is { Length: 0 })
        {
            slug = SlugOf(branch);
        }

        return slug is { Length: > 0 } ? slug : FallbackSlug;
    }

    // The slug a backlog branch should have: the name of the branch
    // without its `bl/` prefix and without the key it names, cleaned up.
    private static string BacklogSlug(string branch)
    {
        string name = WithoutBacklogPrefix(branch);
        int digits = branch.StartsWith(BacklogPrefix, StringComparison.Ordinal) ? DigitCount(name) : 0;
        string rest = digits is > 0 ? name[digits..] : name;
        if (rest is { Length: > 0 } && (rest[0] is '-' or '_'))
        {
            rest = rest[1..];
        }

        // A conventional prefix is not part of the slug: `feat/x` is `x`.
        string slug = SlugOf(WithoutConventionalPrefix(rest));
        if (slug is { Length: 0 })
        {
            slug = SlugOf(branch);
        }

        return slug is { Length: > 0 } ? slug : FallbackSlug;
    }

    // The name without its conventional prefix (`feat/`), when it holds one
    // the dialect allows and something behind it.
    private static string WithoutConventionalPrefix(string name)
    {
        string? prefix = PrefixOf(name);
        return prefix is null || name.Length == prefix.Length + 1 ? name : name[(prefix.Length + 1)..];
    }

    // The slug of a name: its segments, each one cleaned up, joined by
    // slashes.
    private static string SlugOf(string name)
    {
        List<string> segments = [];
        foreach (string segment in name.Split('/'))
        {
            string cleaned = CleanSegment(segment);
            if (cleaned is { Length: > 0 })
            {
                segments.Add(cleaned);
            }
        }

        return string.Join('/', segments);
    }

    // One segment of a slug: lowercased, with every character the dialect
    // does not allow turned into a dash, and without a leading character
    // that is neither a letter nor a digit.
    private static string CleanSegment(string segment)
    {
        StringBuilder builder = new(segment.Length);
        foreach (char character in segment.ToLowerInvariant())
        {
            builder.Append(IsSlugCharacter(character) ? character : '-');
        }

        string cleaned = builder.ToString();
        int start = 0;
        while (start < cleaned.Length && !IsSlugStart(cleaned[start]))
        {
            start++;
        }

        return cleaned[start..];
    }

    // The key a backlog branch names: the digits behind its `bl/` prefix. A
    // branch without that prefix names no key (`2024-cleanup` is a date, not
    // a key).
    private static int? KeyOfBranch(string branch)
    {
        if (!branch.StartsWith(BacklogPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        string name = branch[BacklogPrefix.Length..];
        int digits = DigitCount(name);
        if (digits is 0)
        {
            return null;
        }

        return int.TryParse(
            name[..digits],
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out int key)
            ? key
            : null;
    }

    // The first key of a title, when the title is a backlog title (R-031).
    private static int? FirstKeyOfTitle(string? title)
    {
        if (title is null)
        {
            return null;
        }

        IReadOnlyList<int>? keys = Dialects.BacklogTitleKeys(title);
        return keys is { Count: > 0 } ? keys[0] : null;
    }

    // The name of a branch without its `bl/` prefix.
    private static string WithoutBacklogPrefix(string branch)
        => branch.StartsWith(BacklogPrefix, StringComparison.Ordinal) ? branch[BacklogPrefix.Length..] : branch;

    // The number of digits a name starts with.
    private static int DigitCount(string name)
    {
        int digits = 0;
        while (digits < name.Length && name[digits] is >= '0' and <= '9')
        {
            digits++;
        }

        return digits;
    }

    private static bool IsSlugCharacter(char character)
        => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '-';

    private static bool IsSlugStart(char character)
        => character is (>= 'a' and <= 'z') or (>= '0' and <= '9');
}
