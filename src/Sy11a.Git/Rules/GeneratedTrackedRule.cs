using System.Globalization;
using Sy11a.Gate;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.Rules;

// SYG0115: generated output tracked (case 0010 R-069, S-6, C-13).
//
// A directory of the generated set that the head tracks paths under is
// build or restore output in the tree: it conflicts on every build and
// carries the paths of one machine into every clone.
//
// The rule looks at the whole tree of the head on every run, and not at
// the paths the change touches, as SYG0110 does: a tracked directory blocks
// every pull request until someone untracks it. One finding per directory,
// the outermost one of a path only, on its first tracked path. The fix is
// safe: `git rm -r --cached` in a new commit keeps the files on disk. The
// commit takes no pathspec: `git commit --only -- <dir>` would stage the
// files on disk again.
//
// The rule is not bot-exempt (R-012).
internal sealed class GeneratedTrackedRule : GeneratedOutputCheck
{
    private const string RuleId = "SYG0115";

    public override RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "generated output tracked",
        FullDescription: null,
        HelpUri: null,
        Why: "a tracked build output conflicts on every build and leaks machine paths; the rule keeps the tree free of them",
        Do: "untrack the directory with git rm -r --cached in a new commit and ignore it in .gitignore",
        Not: "do not delete the files from disk, and do not rename the directory to dodge the set");

    // The rule looks at the whole tree on every run: no change triggers it.
    protected override bool IsTriggered(GitChange change) => true;

    protected override Task<RuleOutcome> CheckHeadAsync(GeneratedHead head, CancellationToken ct)
        => Task.FromResult(FindingsOf(head));

    // A finding for each set directory the head tracks paths under.
    private static RuleOutcome FindingsOf(GeneratedHead head)
    {
        List<Finding> findings = [];
        foreach (string directory in GeneratedSet.Present(head.Files, head.Names))
        {
            findings.Add(Finding(directory, GeneratedSet.TrackedUnder(directory, head.Files)));
        }

        return new RuleOutcome(findings, [], GitHubUnavailable: null);
    }

    // The finding of a tracked set directory: how many paths it holds, the
    // first of them, and the fix that untracks it.
    private static Finding Finding(string directory, IReadOnlyList<string> tracked)
    {
        string count = tracked.Count is 1
            ? "1 path"
            : tracked.Count.ToString(CultureInfo.InvariantCulture) + " paths";
        string message = $"{directory}/ is generated output and the head tracks {count} under it ({PathList.Describe(tracked)}): untrack it with git rm -r --cached; the files stay on disk";
        string fix = $"git rm -r --cached -- {ShellQuote.Quote(directory)} && git commit -m {ShellQuote.Quote("chore: untrack " + directory)}";
        return PathFinding.Create(RuleId, tracked[0], directory + "/", message, fix, "error");
    }
}
