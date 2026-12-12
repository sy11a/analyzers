using Sy11a.Gate;
using Sy11a.Git.Inputs;
using Sy11a.Git.Settings;

namespace Sy11a.Git.Rules;

// SYG0110: a local-only file tracked (case 0010 R-063).
//
// A repository names in `git.localOnlyFiles` the files that belong to one
// machine and not to the repository: a handoff of a session, the runtime
// files of a tool. Such a file belongs in .gitignore and not in the tree:
// a tracked one leaks the state of one writer into every clone.
//
// The rule looks at the whole tree of the head, and not at the paths the
// change touches: a file that is tracked blocks every pull request until
// someone untracks it, and untracking it is a safe fix: `git rm --cached`
// in a new commit, which keeps the file on the disk of the writer.
//
// The rule is not bot-exempt (R-012): a bot writes no local-only file.
internal sealed class LocalOnlyFilesRule : IGitRule
{
    private const string RuleId = "SYG0110";

    public RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "a local-only file tracked",
        FullDescription: null,
        HelpUri: null,
        Why: "docs/handoff/next-session.md, a machine-local handoff, was committed three times (#79, #124, #130) and untracked by hand each time (#82, #126, #131); #34 untracked the .lean-worker runtime files",
        Do: "untrack it with git rm --cached in a new commit and keep it in .gitignore",
        Not: "do not drop the glob from localOnlyFiles to pass");

    // The runner skips a rule only for a missing pull request text, a missing branch or an unreachable GitHub; the diff is always loaded, so the flag says the rule checks the change, of which the head tree is a part.
    public RuleInputs Needs => RuleInputs.Diff;

    public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
    {
        // A repository that names no local-only file has none to find, and
        // a run without git cannot read the tree: the rule answers
        // nothing, and it reads no git.
        IReadOnlyList<string> globs = context.Settings.GetStrings(GitSettings.LocalOnlyFilesKey);
        IGitReader? git = context.Git;
        if (globs.Count is 0 || git is null)
        {
            return RuleOutcome.Clean;
        }

        // A git that cannot answer is a failure of the tool (SYG-GIT),
        // not a crash of the run (R-011): the problem ends the run (exit
        // 2) and the report says what could not be read. The id is the
        // one the check command gives the same failure.
        IReadOnlyList<string> files;
        try
        {
            files = await git.ListFilesAtAsync(context.Change.HeadSha, ct).ConfigureAwait(false);
        }
        catch (GitReadException error)
        {
            return RuleOutcome.GitProblem(RuleId, error);
        }

        List<Finding> findings = [];
        foreach (string path in files)
        {
            if (IsLocalOnly(path, globs))
            {
                findings.Add(LocalOnlyFinding(path));
            }
        }

        return new RuleOutcome(findings, [], GitHubUnavailable: null);
    }

    // Whether a path of the head is one of the local-only files: a glob
    // of the settings names it.
    private static bool IsLocalOnly(string path, IReadOnlyList<string> globs)
        => PathGlob.AnyMatch(globs, path);

    // The finding of a tracked local-only file: the file stays on the
    // disk of the writer and leaves the tree. The fix is safe: it adds a
    // commit and touches no shared ref.
    private static Finding LocalOnlyFinding(string path)
    {
        string message = $"{path} is local-only (git.localOnlyFiles) and tracked at the head: untrack it with git rm --cached; the file stays on disk";
        string fix = $"git rm --cached -- {ShellQuote.Quote(path)} && git commit -m {ShellQuote.Quote("chore: untrack " + path)}";
        return PathFinding.Create(RuleId, path, message, fix);
    }
}
