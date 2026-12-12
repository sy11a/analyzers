using System.Globalization;
using System.Text.RegularExpressions;
using Sy11a.Git.Settings;

namespace Sy11a.Git.Rules;

// The grammars of the two dialects of the gate (case 0010 R-030, R-031) and
// the bot exemptions of R-012.
//
// The functions are pure: they read a name and answer a question about it.
// They never touch the repository, so a rule may call them on every name it
// sees.
internal static partial class Dialects
{
    // The parts of a conventional title: the type, the scope, the breaking
    // mark and the subject (R-030).
    //
    // The scope is null when the title carries none, and the breaking mark
    // is a mark and not a text: the title holds it as `!` behind the scope.
    internal sealed record ConventionalTitleParts(string Type, string? Scope, bool Breaking, string Subject);

    // The eleven types of the conventional dialect (R-030). The list is the
    // one place the types are written, so the title and the branch cannot
    // disagree about them.
    public static IReadOnlyList<string> ConventionalTypes { get; } =
    [
        "feat", "fix", "docs", "test", "ci", "build", "chore", "refactor", "perf", "revert", "style",
    ];

    // The types as the messages of the rules list them.
    public static string ConventionalTypesText { get; } = string.Join(", ", ConventionalTypes);

    // The prefixes a conventional branch may hold (R-030): the types of the
    // dialect and the two the operator approved for this repository and for
    // `sy11a_investigations` (G2).
    private static readonly IReadOnlyList<string> _conventionalBranchPrefixes =
    [
        .. ConventionalTypes,
        "feature",
        "research",
    ];

    // The conventional title of R-030: `type(scope)!: subject`. The scope and
    // the `!` are optional, the scope is a comma list of names, and the
    // subject may not be empty.
    [GeneratedRegex(@"\A(?<type>[a-z]+)(?:\((?<scope>[^,()\s]+(?: *, *[^,()\s]+)*)\))?(?<bang>!)?: (?<subject>.+)\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ConventionalTitlePattern { get; }

    // The conventional branch of R-030: `<prefix>/<slug>`, where the slug is
    // a lowercase name that may hold further `/` segments.
    [GeneratedRegex(@"\A(?<prefix>[a-z]+)/(?<slug>[a-z0-9][a-z0-9.-]*(?:/[a-z0-9][a-z0-9.-]*)*)\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ConventionalBranchPattern { get; }

    // The backlog title of R-031: `BL-NNN: subject`, with several keys
    // separated by `+` or `,`. The separator is lenient on purpose (operator
    // ruling 2026-11-08): white space around `+` and after `,` is optional,
    // so `BL-1+BL-2`, `BL-1 + BL-2`, `BL-1,BL-2` and `BL-1, BL-2` all pass.
    [GeneratedRegex(@"\A(?<keys>BL-[0-9]+(?:(?:[ ]*\+[ ]*|,[ ]*)BL-[0-9]+)*): (?<subject>.+)\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BacklogTitlePattern { get; }

    // A backlog key, read out of the keys of a title (R-031).
    [GeneratedRegex(@"BL-(?<key>[0-9]+)", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BacklogKeyPattern { get; }

    // The backlog branch of R-031: `bl/NNN-slug`, with the slug of the
    // conventional branch.
    [GeneratedRegex(@"\Abl/(?<key>[0-9]+)-(?<slug>[a-z0-9][a-z0-9.-]*(?:/[a-z0-9][a-z0-9.-]*)*)\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BacklogBranchPattern { get; }

    // The release title of R-012: `chore(<branch>): release <version>`. The
    // scope is any text without a closing parenthesis and the version is
    // version-shaped (operator ruling 2026-11-08): `MAJOR.MINOR.PATCH` with
    // an optional `-prerelease` and `+build` suffix of dot-separated
    // `[0-9A-Za-z-]+` identifiers. No `v` prefix: release-please writes the
    // bare version. A title such as `chore(master): release the hounds`
    // is no release title.
    [GeneratedRegex(@"\Achore\((?<scope>[^)]+)\): release (?<version>[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?)\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BotReleaseTitlePattern { get; }

    // The dialect the settings file names (R-020): the conventional dialect,
    // unless the file names the backlog one. The run context reads it.
    public static string DialectOf(string? name)
    {
        return string.Equals(name, GitSettings.BacklogDialect, StringComparison.Ordinal)
            ? GitSettings.BacklogDialect
            : GitSettings.ConventionalDialect;
    }

    // Whether the title is a conventional title (R-030).
    public static bool IsConventionalTitle(string title)
    {
        ArgumentNullException.ThrowIfNull(title);

        return ConventionalParts(title) is not null;
    }

    // The parts of a conventional title: the type, the scope, the breaking
    // mark and the subject, or null when the title is no conventional title
    // (R-030).
    //
    // The parts are the one reading of a title, so the rule that reads the
    // type of a title and the rule that rewrites one cannot disagree about
    // what the title holds.
    public static ConventionalTitleParts? ConventionalParts(string title)
    {
        ArgumentNullException.ThrowIfNull(title);

        Match match = ConventionalTitlePattern.Match(title);
        if (!match.Success
            || !ConventionalTypes.Contains(match.Groups["type"].Value, StringComparer.Ordinal)
            || !HasSubject(match.Groups["subject"].Value))
        {
            return null;
        }

        string scope = match.Groups["scope"].Value;
        return new ConventionalTitleParts(
            Type: match.Groups["type"].Value,
            Scope: scope.Length > 0 ? scope : null,
            Breaking: match.Groups["bang"].Success,
            Subject: match.Groups["subject"].Value);
    }

    // The title with another type: the type is replaced, and the scope, the
    // breaking mark and the subject are kept (R-030).
    //
    // A type the gate cannot choose is a placeholder, and the writer fills
    // it in: the type of a change that touches code is his.
    public static string WithType(ConventionalTitleParts parts, string type)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(type);

        string scope = parts.Scope is { Length: > 0 } name ? "(" + name + ")" : string.Empty;
        string bang = parts.Breaking ? "!" : string.Empty;
        return type + scope + bang + ": " + parts.Subject;
    }

    // Whether the branch is a conventional branch (R-030).
    public static bool IsConventionalBranch(string branch)
    {
        ArgumentNullException.ThrowIfNull(branch);

        Match match = ConventionalBranchPattern.Match(branch);
        return match.Success
            && _conventionalBranchPrefixes.Contains(match.Groups["prefix"].Value, StringComparer.Ordinal);
    }

    // The prefixes as the messages of the rules list them.
    public static string ConventionalBranchPrefixesText { get; } = string.Join(", ", _conventionalBranchPrefixes);

    // Whether a name is one of the prefixes a conventional branch may hold
    // (R-030): the types of the dialect and the two the operator approved.
    // A branch keeps the prefix it already has when it is one of them.
    public static bool IsConventionalBranchPrefix(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);

        return _conventionalBranchPrefixes.Contains(prefix, StringComparer.Ordinal);
    }

    // The keys of a backlog title (R-031), in the order the title holds
    // them, or null when the title is not a backlog title.
    public static IReadOnlyList<int>? BacklogTitleKeys(string title)
    {
        ArgumentNullException.ThrowIfNull(title);

        Match match = BacklogTitlePattern.Match(title);
        if (!match.Success || !HasSubject(match.Groups["subject"].Value))
        {
            return null;
        }

        MatchCollection keys = BacklogKeyPattern.Matches(match.Groups["keys"].Value);
        int[] numbers = new int[keys.Count];
        for (int index = 0; index < keys.Count; index++)
        {
            if (!int.TryParse(keys[index].Groups["key"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int key))
            {
                // A key the gate cannot hold as a number is no key.
                return null;
            }

            numbers[index] = key;
        }

        return numbers;
    }

    // The key of a backlog branch (R-031), or null when the branch is not a
    // backlog branch.
    public static int? BacklogBranchKey(string branch)
    {
        ArgumentNullException.ThrowIfNull(branch);

        Match match = BacklogBranchPattern.Match(branch);
        if (!match.Success)
        {
            return null;
        }

        return int.TryParse(match.Groups["key"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int key)
            ? key
            : null;
    }

    // Whether the pull request is a bot's and is exempt from the naming, the
    // attribution and the generated-file rules (R-012).
    public static bool IsBotExempt(string? branch, string? title)
    {
        if (branch is not null
            && (branch.StartsWith("release-please--", StringComparison.Ordinal)
                || branch.StartsWith("dependabot/", StringComparison.Ordinal)))
        {
            return true;
        }

        return title is not null && BotReleaseTitlePattern.IsMatch(title);
    }

    // The subject of a title is there when it holds a character that is not
    // white space: a subject of spaces is no subject.
    private static bool HasSubject(string subject)
        => !subject.AsSpan().Trim().IsEmpty;
}
