using Sy11a.Gate;
using Sy11a.Git.Inputs;
using Sy11a.Git.Settings;

namespace Sy11a.Git.Rules;

// SYG0104: the type of the title of the pull request against the paths the
// diff changes (case 0010 R-050, R-053, S-4).
//
// The type decides the section of the changelog and the version bump, so a
// type that does not match the diff hides a change or bumps a version for
// nothing. The rule needs the text of the pull request (the title is in it)
// and the diff (the paths it changes).
//
// The rule belongs to the conventional dialect: the backlog dialect has no
// type (R-031). A title that is not conventional is SYG0102's, and a bot's
// pull request is exempt (R-012).
internal sealed class TypeAgainstDiffRule : IGitRule
{
    private const string RuleId = "SYG0104";

    // The placeholder of a type the gate cannot choose: the type of a
    // change that touches code is the writer's (R-050).
    private const string TypePlaceholder = "<type>";

    // The kinds of the advisory signals of R-053.
    private const string BuildOnlyKind = "type-build-only";
    private const string HiddenCodeKind = "type-hidden-code";

    public RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "the type of the title does not match the diff",
        FullDescription: null,
        HelpUri: null,
        Why: "#6 and #10 were docs titles on changes to non-text files; the type decides the changelog section and the version bump",
        Do: "type a text-only change docs, and give a change that touches code the type of the code change",
        Not: "do not move code into a docs PR to keep the type");

    public RuleInputs Needs => RuleInputs.PullRequestText | RuleInputs.Diff;

    public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
    {
        Dialects.ConventionalTitleParts? parts = Parts(context);
        IReadOnlyList<ChangedPath> changed = context.Change.ChangedPaths;
        if (parts is null || changed.Count is 0)
        {
            return Task.FromResult(RuleOutcome.Clean);
        }

        IReadOnlyList<string> extraText = context.Settings.GetStrings(GitSettings.SplitCodeAndTextTextKey);
        List<string> notText = NotTextPaths(changed, extraText);

        List<Finding> findings = FindingsOf(context.Change.PullRequest!, parts, notText, extraText);
        List<AdvisorySignal> advisory = SignalsOf(parts, changed, extraText);

        return Task.FromResult(new RuleOutcome(findings, advisory, GitHubUnavailable: null));
    }

    // The parts of the title of the pull request, or null when the rule
    // does not apply: the title of a bot is exempt (R-012), and a title
    // that is not conventional is SYG0102's.
    private static Dialects.ConventionalTitleParts? Parts(RunContext context)
    {
        string title = context.Change.PullRequest!.Title;
        if (Dialects.IsBotExempt(context.Change.Branch, title))
        {
            return null;
        }

        return TypeRules.Parts(context);
    }

    // The paths of the diff that are no text paths (R-050): a text path is
    // the documentation of the repository, its licence and the paths the
    // settings file adds.
    private static List<string> NotTextPaths(IReadOnlyList<ChangedPath> changed, IReadOnlyList<string> extraText)
    {
        List<string> notText = [];
        foreach (ChangedPath path in changed)
        {
            if (!PathClasses.IsText(path.Path, extraText))
            {
                notText.Add(path.Path);
            }
        }

        return notText;
    }

    // The findings of a type that does not match the diff (R-050): a docs
    // title on a change that touches code, and a type that is no docs on a
    // change that touches text only.
    private static List<Finding> FindingsOf(
        PullRequestText pullRequest,
        Dialects.ConventionalTitleParts parts,
        List<string> notText,
        IReadOnlyList<string> extraText)
    {
        List<Finding> findings = [];

        if (parts.Type == TypeRules.DocsType && notText.Count > 0)
        {
            findings.Add(DocsOnCodeFinding(pullRequest, parts, notText, extraText));
        }
        else if (parts.Type != TypeRules.DocsType && notText.Count is 0)
        {
            findings.Add(TextOnlyFinding(pullRequest, parts));
        }

        return findings;
    }

    // The finding of a docs title on a change that touches code: the path
    // the diff changes, and a type the writer must choose. A diff whose
    // paths that are no text paths are all test paths has a known type, so
    // the fix names that type (R-050, R-051).
    private static Finding DocsOnCodeFinding(
        PullRequestText pullRequest,
        Dialects.ConventionalTitleParts parts,
        List<string> notText,
        IReadOnlyList<string> extraText)
    {
        if (AllTests(notText))
        {
            string testMessage =
                $"the title is typed docs but the diff changes {PathList.Describe(notText)}: the type is test";
            return MessageFinding.Title(
                RuleId,
                pullRequest,
                testMessage,
                Dialects.WithType(parts, TypeRules.TestType));
        }

        string type = NoCode(notText, extraText)
            ? "the type of the change"
            : "the type of the code change";
        string message =
            $"the title is typed docs but the diff changes {PathList.Describe(notText)}: write {type}";
        return MessageFinding.Title(RuleId, pullRequest, message, Dialects.WithType(parts, TypePlaceholder), placeholder: true);
    }

    // Whether every path the diff changes that is no text path is a test
    // path: such a change is a test change, and its type is known.
    private static bool AllTests(IReadOnlyList<string> notText)
    {
        foreach (string path in notText)
        {
            if (!PathClasses.IsTest(path))
            {
                return false;
            }
        }

        return true;
    }

    // Whether no path the diff changes that is no text path is a code path:
    // such a change (build, CI, test and neutral paths in any mix) touches
    // no code.
    private static bool NoCode(IReadOnlyList<string> notText, IReadOnlyList<string> extraText)
    {
        foreach (string path in notText)
        {
            if (PathClasses.IsCode(path, extraText))
            {
                return false;
            }
        }

        return true;
    }

    // The finding of a type that is no docs on a change that touches text
    // only: the type of such a change is known, and the title carries it.
    private static Finding TextOnlyFinding(PullRequestText pullRequest, Dialects.ConventionalTitleParts parts)
    {
        return MessageFinding.Title(
            RuleId,
            pullRequest,
            "the diff changes only text paths, so the type is docs",
            Dialects.WithType(parts, TypeRules.DocsType));
    }

    // The advisory signals of R-053: a change that is build or CI only
    // under a type that bumps the version, and a code change under a type
    // that hides it.
    private static List<AdvisorySignal> SignalsOf(
        Dialects.ConventionalTitleParts parts,
        IReadOnlyList<ChangedPath> changed,
        IReadOnlyList<string> extraText)
    {
        List<AdvisorySignal> signals = [];

        if (IsBuildOnly(parts, changed, extraText) && !IsDepsScope(parts.Scope))
        {
            signals.Add(BuildOnlySignal(parts));
        }

        string? hidden = HiddenCodePath(parts, changed, extraText);
        if (hidden is not null)
        {
            signals.Add(HiddenCodeSignal(parts, hidden));
        }

        return signals;
    }

    // The signal of a change that is build or CI only under a type that
    // bumps the version (R-053).
    private static AdvisorySignal BuildOnlySignal(Dialects.ConventionalTitleParts parts)
    {
        return new AdvisorySignal(
            Kind: BuildOnlyKind,
            Path: null,
            Line: 1,
            Message: $"the diff changes only build or CI paths, typed {parts.Type}",
            Detail: null);
    }

    // The signal of a code change under a type that hides it (R-053).
    private static AdvisorySignal HiddenCodeSignal(Dialects.ConventionalTitleParts parts, string path)
    {
        return new AdvisorySignal(
            Kind: HiddenCodeKind,
            Path: null,
            Line: 1,
            Message: $"the {parts.Type} title hides a code change: {path}",
            Detail: null);
    }

    // Whether the diff changes build or CI paths only, under a type that
    // bumps the version (R-053). Neutral paths are ignored.
    private static bool IsBuildOnly(
        Dialects.ConventionalTitleParts parts,
        IReadOnlyList<ChangedPath> changed,
        IReadOnlyList<string> extraText)
    {
        if (parts.Type is not ("feat" or TypeRules.FixType))
        {
            return false;
        }

        bool build = false;
        foreach (ChangedPath path in changed)
        {
            if (PathClasses.IsNeutral(path.Path, extraText))
            {
                continue;
            }

            if (!PathClasses.IsBuildOrCi(path.Path, extraText))
            {
                return false;
            }

            build = true;
        }

        return build;
    }

    // Whether the scope of the title names the dependencies: a change of
    // the dependencies is a change of its own (R-053).
    private static bool IsDepsScope(string? scope)
    {
        if (scope is null)
        {
            return false;
        }

        foreach (string name in scope.Split(','))
        {
            if (string.Equals(name.Trim(), "deps", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // The first code path of the diff, when the type of the title hides a
    // code change (R-053).
    private static string? HiddenCodePath(
        Dialects.ConventionalTitleParts parts,
        IReadOnlyList<ChangedPath> changed,
        IReadOnlyList<string> extraText)
    {
        if (parts.Type is not ("chore" or "ci" or "build"))
        {
            return null;
        }

        foreach (ChangedPath path in changed)
        {
            if (PathClasses.IsCode(path.Path, extraText))
            {
                return path.Path;
            }
        }

        return null;
    }
}
