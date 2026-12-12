using Sy11a.Gate;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.Rules;

// SYG0114: generated output not ignored (case 0010 R-068, S-6, C-13).
//
// A directory of the generated set that the head has, or that a project or
// a `package.json` of the head writes, must be ignored by a `.gitignore` of
// the head: otherwise the next `git add -A` of a writer commits it.
//
// Only the `.gitignore` files of the head count, read with git's own
// semantics (GitIgnoreRules): core.excludesFile, the user's own ignore
// file and `.git/info/exclude` belong to one machine, and a clone does not
// have them.
//
// The finding sits on the `.gitignore` the fix edits and names the line to
// add: the directory name with a slash in the root `.gitignore`, unless a
// deeper `.gitignore` includes the directory again; then the line goes to
// the nearest `.gitignore` above the directory, anchored there, so it is
// the last line that matches. The fix is safe: it appends the line and
// commits that one file.
//
// The rule reads git only when the change touches what the answer depends
// on: a `.gitignore`, a project, a `package.json` or the settings file.
// It is not bot-exempt (R-012).
internal sealed class GeneratedIgnoredRule : GeneratedOutputCheck
{
    private const string RuleId = "SYG0114";

    private const string RootGitIgnore = ".gitignore";

    public override RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "generated output not ignored",
        FullDescription: null,
        HelpUri: null,
        Why: "the 124 projects of this repository build into bin/ and obj/ beside them and only the root .gitignore's bin/ and obj/ lines keep that output out of git status; a project outside such a line, or a clone whose writer relies on a global ignore, commits its build output with the next git add -A",
        Do: "add the line the finding names to the .gitignore in the same pull request",
        Not: "do not rely on core.excludesFile or .git/info/exclude: a clone does not have them");

    protected override bool IsTriggered(GitChange change) => GeneratedSet.TouchesIgnoreInputs(change);

    // The check of the head: its set directories, its `.gitignore` files,
    // and a finding for each directory they leave unignored.
    protected override async Task<RuleOutcome> CheckHeadAsync(GeneratedHead head, CancellationToken ct)
    {
        IReadOnlyList<string> directories = head.PresentOrProducible();
        if (directories.Count is 0)
        {
            return RuleOutcome.Clean;
        }

        Dictionary<string, string> gitIgnores = await ReadGitIgnoresAsync(head, ct).ConfigureAwait(false);
        GitIgnoreRules rules = RulesOf(gitIgnores);
        List<Finding> findings = [];
        foreach (string directory in directories.Where(directory => !rules.IsIgnoredDirectory(directory)))
        {
            findings.Add(Finding(directory, head.Files, rules, gitIgnores));
        }

        return new RuleOutcome(findings, [], GitHubUnavailable: null);
    }

    // The texts of the head's `.gitignore` files, by path. A file git has
    // no text for (a submodule entry) is left out.
    private static async Task<Dictionary<string, string>> ReadGitIgnoresAsync(GeneratedHead head, CancellationToken ct)
    {
        Dictionary<string, string> texts = [with(StringComparer.Ordinal)];
        foreach (string path in head.Files.Where(static path => GeneratedSet.IsGitIgnore(path)))
        {
            string? text = await head.Git.ReadFileAtAsync(head.Sha, path, ct).ConfigureAwait(false);
            if (text is not null)
            {
                texts[path] = text;
            }
        }

        return texts;
    }

    private static GitIgnoreRules RulesOf(Dictionary<string, string> gitIgnores)
    {
        List<GitIgnorePattern> patterns = [];
        foreach ((string path, string text) in gitIgnores)
        {
            patterns.AddRange(GitIgnorePattern.Parse(GeneratedSet.DirectoryOf(path), text));
        }

        return new GitIgnoreRules(patterns);
    }

    // The finding of a directory no `.gitignore` ignores: the line to add,
    // the file it goes to, and the fix that appends and commits it.
    private static Finding Finding(
        string directory,
        IReadOnlyList<string> files,
        GitIgnoreRules rules,
        Dictionary<string, string> gitIgnores)
    {
        (string target, string line) = LineToAdd(directory, rules, gitIgnores);
        string? producer = GeneratedSet.ProducerOf(directory, files);
        string why = producer is null ? "the head tracks paths under it" : $"{producer} {Verb(producer)} into it";
        string message = $"{directory}/ is generated output ({why}) and no .gitignore of the head ignores it: add the line '{line}' to {target}";
        return PathFinding.Create(RuleId, target, directory + "/", message, FixOf(target, line, gitIgnores), "error");
    }

    // What a producer does to its directory: a project builds into it, a
    // `package.json` installs into it.
    private static string Verb(string producer)
        => producer.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ? "builds" : "installs";

    // The `.gitignore` and the line that ignore the directory: the name in
    // the root file when that is enough, else the directory anchored in the
    // nearest `.gitignore` above it, whose last line wins.
    private static (string Target, string Line) LineToAdd(string directory, GitIgnoreRules rules, Dictionary<string, string> gitIgnores)
    {
        string nameLine = GeneratedSet.FileName(directory) + "/";
        if (rules.WithAppended(RootGitIgnore, nameLine).IsIgnoredDirectory(directory))
        {
            return (RootGitIgnore, nameLine);
        }

        string nearest = NearestGitIgnore(directory, gitIgnores);
        string baseDirectory = GeneratedSet.DirectoryOf(nearest);
        string relative = baseDirectory.Length is 0 ? directory : directory[(baseDirectory.Length + 1)..];
        return (nearest, "/" + relative + "/");
    }

    // The deepest `.gitignore` of the head in an ancestor of the directory.
    private static string NearestGitIgnore(string directory, Dictionary<string, string> gitIgnores)
    {
        string nearest = RootGitIgnore;
        foreach (string path in gitIgnores.Keys)
        {
            string baseDirectory = GeneratedSet.DirectoryOf(path);
            bool above = directory.StartsWith(baseDirectory + "/", StringComparison.Ordinal);
            if (above && path.Length > nearest.Length)
            {
                nearest = path;
            }
        }

        return nearest;
    }

    // The fix: append the line (after a line break when the file does not
    // end in one), stage and commit that one file. Every value is quoted
    // for the shell.
    private static string FixOf(string target, string line, Dictionary<string, string> gitIgnores)
    {
        bool needsBreak = gitIgnores.TryGetValue(target, out string? text) && text.Length > 0 && !text.EndsWith('\n', StringComparison.Ordinal);
        string format = needsBreak ? "\\n%s\\n" : "%s\\n";
        string file = ShellQuote.Quote(target);
        return $"printf {ShellQuote.Quote(format)} {ShellQuote.Quote(line)} >> {file}"
            + $" && git add -- {file}"
            + $" && git commit -m {ShellQuote.Quote("chore: ignore " + line)} -- {file}";
    }
}
