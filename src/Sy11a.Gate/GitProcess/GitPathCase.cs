using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text;

namespace Sy11a.Gate.GitProcess;

// The case rule of a repository's paths, asked of the repository and not
// of the running OS (#1246 follow-up, opus batch 92985711 minor 4): git
// itself decides whether two spellings that differ only in case name one
// file, and it says so in core.ignorecase - true where the file system
// under the repository folds the case of a path (git's own default on
// Windows and macOS, or an explicit setting on a volume mounted so),
// false or unset where it does not (Linux's own rule, and a
// case-sensitive APFS volume). The value is read once per repository
// root with `git config --type=bool --get core.ignorecase` - the type
// makes git itself spell the answer true or false, whatever spelling
// the configuration holds; yes, on and 1 are true to git too - through
// the one bounded one-shot run every synchronous git probe of the gate
// starts (GitRepositoryRoot.RunOneShot).
//
// Only the answer `true` makes the rule OrdinalIgnoreCase; a `false`, an
// unset key (git exits 1 and writes nothing), a git that could not
// start, a deadline or a cap leaves the rule Ordinal. That answer never
// folds two distinct paths into one, and it is safe exactly because the
// lint widens a case-variant miss into a whole new file (a case-variant
// import that misses IsTracked is widened by IsNewImport): a probe that
// failed costs a false "new" and never a quietly unchanged file - a
// missed changed-lines lookup alone would read as unchanged, so it is
// the whole-new-file widening the safe answer leans on. The gate's
// layers reach this rule through PathHelper (PathCaseComparisonFor /
// PathCaseComparerFor), the one shared face of it.
internal static class GitPathCase
{
    // One rule per repository root, read once: every map of a process
    // lifetime that asks for the rule of a root shares the answer, so a
    // lookup costs no git of its own. The key is the normalised full
    // path of the root (Path.GetFullPath, the trailing separator
    // trimmed - not PathHelper.NormalizeAbsolute, whose namespace this
    // layer may not use), so two spellings of one root - with and
    // without the trailing separator, or a relative spelling against
    // the current directory - are the one root they name and share one
    // rule. A probe that failed is never written here (opus fix f1f2
    // minor 2): a deadline under contention or a transient start failure
    // answers Ordinal for that call alone and is asked again, so one
    // bad moment cannot pin the case-sensitive rule on a case-folding
    // repository for the rest of the process lifetime.
    private static readonly ConcurrentDictionary<string, StringComparison> _rules = new(StringComparer.Ordinal);

    // The rule of the repository root, as a comparison.
    internal static StringComparison Comparison(string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        string root = RootKey(repositoryRoot);
        return _rules.TryGetValue(root, out StringComparison rule) ? rule : AskOnce(root);
    }

    // The cache key of one root: the full path of the spelling, its
    // trailing separator trimmed. GetFullPath is lexical and throws on
    // a spelling it cannot resolve at all; such a spelling is its own
    // key, as spelled, so the ask below still runs on something.
    private static string RootKey(string repositoryRoot)
    {
        string full;
        try
        {
            full = Path.GetFullPath(repositoryRoot);
        }
        catch (ArgumentException) { return Path.TrimEndingDirectorySeparator(repositoryRoot); }
        catch (PathTooLongException) { return Path.TrimEndingDirectorySeparator(repositoryRoot); }
        catch (NotSupportedException) { return Path.TrimEndingDirectorySeparator(repositoryRoot); }

        return Path.TrimEndingDirectorySeparator(full);
    }

    // The rule of the repository root, as the comparers of the
    // dictionaries and sets keyed by repository path take it.
    internal static StringComparer Comparer(string repositoryRoot)
        => StringComparer.FromComparison(Comparison(repositoryRoot));

    // Ask once and keep only an answer git really gave: the rule of a
    // completed read is shared by every later call of the process, a
    // failed probe is kept for none of them. Two calls may ask in
    // parallel - both ask the same repository, so a race costs one run
    // too many and never two different rules.
    private static StringComparison AskOnce(string root)
    {
        StringComparison? answer = Ask(root);
        if (answer is { } rule)
        {
            _ = _rules.TryAdd(root, rule);
        }

        return answer ?? StringComparison.Ordinal;
    }

    // The rule of one root, asked of the git of that root, or null
    // where the probe failed and no answer came. No trusted git (the
    // ownership check refused it, or no absolute PATH entry holds it) is
    // a failed probe like every other refusal - answered Ordinal, kept
    // for no later call - because the git the next call resolves may be
    // one that answers.
    private static StringComparison? Ask(string repositoryRoot)
    {
        SandboxProgramResolution git = GitExecutable.ResolveTrusted(repositoryRoot);
        if (git.Path is not { } gitPath)
        {
            return null;
        }

        try
        {
            return Read(gitPath, repositoryRoot);
        }
        catch (InvalidOperationException) { return null; }
        catch (Win32Exception) { return null; }
        catch (PlatformNotSupportedException) { return null; }
        catch (IOException) { return null; }
    }

    // The read itself: `git config --type=bool --get core.ignorecase`,
    // the shared bounded one-shot run of the gate's synchronous git
    // probes (GitRepositoryRoot.RunOneShot: the trusted git, the pinned
    // environment, the bounded core). A run that failed (a refusal, a
    // deadline, a cap) or exited on a code git answers nothing on (0
    // prints the value, 1 says the key is unset) is a failed probe:
    // answered Ordinal, cached for no later call. Exit 0 with the word
    // `true` is the folding rule; `false` and the unset key are Ordinal
    // - answers of a git that answered.
    private static StringComparison? Read(string gitPath, string repositoryRoot)
    {
        BoundedChildCore.ChildRun run = GitRepositoryRoot.RunOneShot(
            gitPath,
            repositoryRoot,
            _configArguments,
            OutputCap,
            ErrorCap,
            ErrorCeiling,
            _deadline);
        if (run.Failure is not null || run.ExitCode is not (0 or 1))
        {
            return null;
        }

        string answer = Encoding.UTF8.GetString(run.Output.Span).Trim();
        return answer.Equals("true", StringComparison.Ordinal)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
    }

    // The words of the read: `git config --type=bool --get
    // core.ignorecase` - the type so that git normalises the spelling of
    // the answer itself (yes, on, 1 and true all print true, false and
    // its spellings print false).
    private static readonly string[] _configArguments = ["config", "--type=bool", "--get", "core.ignorecase"];

    // The bounds of the read: the answer is one word, so 4 KiB of stdout
    // is far above it; the stderr is kept to the 64 KiB the runner keeps
    // of a git's stderr and drained up to 1 MiB, past which a git that
    // never stops writing is killed as a breach.
    private const long OutputCap = 4 * 1024;

    private const long ErrorCap = BoundedGit.StderrCapBytes;

    private const long ErrorCeiling = 1024 * 1024;

    // The deadline of the read: a git that hangs on it must not hold the
    // gate that asked for the rule of its repository.
    private static readonly TimeSpan _deadline = TimeSpan.FromSeconds(5);
}
