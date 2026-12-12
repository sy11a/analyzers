using Sy11a.Gate;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Opsec.Inputs;

// The index a commit hands its pre-commit hook (M1 of the security review over
// #1300 + #1305): `git commit` - a plain one, `-a`, `<paths>` or `--only` - runs
// the hook with GIT_INDEX_FILE naming the index of the commit being made (the
// .git/index.lock it holds, or a next-index-*.lock of a newer git), and .git/index
// still holds the last commit's state until the commit lands. A load that
// lets its git children read the default index scans the wrong content and exits
// 0 - the commit goes through unseen - so this load reads the variable git handed
// down and hands the index it names to the run's own git children, in either
// mode (n7 of the review over #1307: a hook that runs `check --full` reads the
// same handed index, never the stale default).
//
// Where the value is read from: the gate's own process environment. The shared
// strip (GitEnvironment) takes every inherited GIT_* word off each CHILD's start
// info alone - it never mutates the gate's own environment - so the inherited
// value is readable here, ahead of any child the run starts. Reading it is the
// opt-in of this load alone: the strip itself stays as it is (#893), and every
// other gate and every other read keeps the behaviour it had, for the model the
// strip's own header holds (the environment is the operator's, the repository
// content is hostile - an index of the checkout pointed at by an inherited word
// is a read this gate refuses to make on any path but the hook's, whose index is
// the very content under check).
//
// The value is validated before any child reads it, and an invalid one is a
// refusal (GitReadException - SYO-GIT, exit 2 through the shared failure flow),
// never a silent fall back to the default .git/index: that fall-back is the hole
// this class closes. The checks, in the order they refuse:
// - set but empty is no index named at all (the manual run: the
//   default index is the run's own word, not a fall-back);
// - resolvable: git 2.38+ hands the plain commit's hook the index it is about
//   to write as a path RELATIVE to the top of the work tree (the directory
//   every hook runs in), so a relative word is resolved against the run's own
//   current directory the way git resolves it, and the checks below run on
//   the resolved path;
// - a regular file, not a directory and not a link (the shared path helper's
//   own link probe): the index of a commit is a file git wrote, and a link at
//   that place is a word of someone else;
// - inside the repository's git directory (`rev-parse --git-dir`) or its common
//   one (`--git-common-dir` - a linked work tree keeps its index under the
//   worktree's own git dir, beside objects of the common): the word cannot point
//   the read at a foreign repository's index, however well-formed.
// The checks read the file as it is spelled and as it resolves (PathHelper):
// the containment runs on the resolved paths, so a link on the way to a real
// index of the git dir is neither a refusal nor a hole, while a link AT the
// named place is the refusal above.
internal static class InheritedIndex
{
    // The one environment word this load reads and hands on: the name git itself
    // uses, and the one name of it the bounded runner's allowlist carries
    // (GitEnvAllowlist), so the pair the staged children take is a word the
    // runner already knows.
    internal const string VariableName = "GIT_INDEX_FILE";

    // The words of the directory probe: git's own answer of where the index it
    // keeps lives, asked of the same repository the staged run reads, through
    // the same bounded runner (R-003: every git call goes through BoundedGit).
    private static readonly string[] _gitDirArguments = ["rev-parse", "--git-dir", "--git-common-dir"];

    // The bounds of the directory probe: two short paths are its whole answer,
    // so 64 KiB is far above it, and a git that hangs on a rev-parse must not
    // hold the run - the root probe's own five seconds (GitRepositoryRoot).
    private const long MaxOutputBytes = 64 * 1024;

    private static readonly TimeSpan _deadline = TimeSpan.FromSeconds(5);

    // The index the run was handed, or null when none was: the validated,
    // resolved path of the file git named, for the run's children's one
    // environment word. Throws GitReadException when the value is set and
    // invalid - the refusal M1 asks for, ahead of every git read of the load.
    public static async Task<string?> ResolveAsync(string repositoryRoot, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        string? inherited = Environment.GetEnvironmentVariable(VariableName);
        if (string.IsNullOrEmpty(inherited))
        {
            return null;
        }

        // The value may be relative: git 2.38+'s plain commit hands the hook the
        // next-index spelling of the index it is about to write
        // (.git/next-index-<pid>.lock) as a path RELATIVE to the top of the work
        // tree - the directory git runs every hook in - while the partial
        // spellings (-a, <paths>) hand the absolutized lock of the real index.
        // A relative word is resolved the way git itself resolves it, against
        // the run's own current directory, and every check below runs on the
        // resolved path: the containment is the guard that keeps a word of the
        // environment - relative or not - from pointing the read anywhere but
        // the repository's own git directory.
        string full;
        try
        {
            full = Path.GetFullPath(inherited);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw Refused("the path it names cannot be resolved as a file system path", ex);
        }

        string resolved = PathHelper.ResolveFinal(full)
            ?? throw Refused($"the path it names cannot be resolved ({PathHelper.UnresolvableReason})");

        // The named place itself must be the file, not a link to one: a link at
        // that place is a word of someone else, whichever target it names.
        if (IsLink(full))
        {
            throw Refused("the file it names is a link, not a regular file");
        }

        // The directory first: File.Exists answers false for a directory too, so
        // the other order would call a directory missing - the wrong reason for
        // the refusal (the list load's own rule).
        if (Directory.Exists(full))
        {
            throw Refused("the path it names is a directory, not a regular file");
        }

        if (!File.Exists(full))
        {
            throw Refused("the file it names does not exist");
        }

        if (!await LiesInsideAGitDirectoryAsync(repositoryRoot, resolved, ct).ConfigureAwait(false))
        {
            throw Refused("the file it names lies outside the repository's git directory");
        }

        return resolved;
    }

    // Whether the resolved index lies inside the repository's own git directory
    // or its common one: `rev-parse` answers the two (the git dir may be a
    // relative spelling from the root - it is resolved against the repository
    // the probe runs in - and both answers are resolved like the index was, so
    // the containment compares real paths). A git that answers anything else, or
    // no git at all, is the bounded read's own refusal - never a containment
    // this check grants by silence.
    private static async Task<bool> LiesInsideAGitDirectoryAsync(string repositoryRoot, string resolvedIndex, CancellationToken ct)
    {
        string output = await GitRunText.RunAsync(
            repositoryRoot, _gitDirArguments, new BoundedGit.GitRunOptions(MaxOutputBytes, _deadline), ct).ConfigureAwait(false);

        string command = GitCommandText.Of(_gitDirArguments);
        List<string> answers = [];
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length is not 0)
            {
                answers.Add(line);
            }
        }

        if (answers.Count is not 2)
        {
            throw new GitReadException($"{command}: answered {answers.Count} paths where the git directory and the common one were expected");
        }

        foreach (string answer in answers)
        {
            string directory;
            try
            {
                directory = Path.GetFullPath(answer, repositoryRoot);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new GitReadException($"{command}: answered a path that cannot be resolved as a file system path", ex);
            }

            string? resolved = PathHelper.ResolveFinal(directory);
            if (resolved is not null && PathHelper.IsUnder(resolvedIndex, resolved))
            {
                return true;
            }
        }

        return false;
    }

    // Whether the path's own last component is a link: the shared path helper's
    // probe (PathHelper) - the attributes read for the reparse-point flag, the
    // target read only when they say it is one, a missing path no link, and a
    // read that fails the answer of fail-closed (true), so no unreadable place
    // passes for a plain file.
    private static bool IsLink(string path)
    {
        try
        {
            if (!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                return false;
            }

            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            return info.LinkTarget is not null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return true;
        }
    }

    // The refusal of an inherited index the load will not honour: the
    // reason names what was wrong, never the value it names - the value is a
    // word of the environment, and the report is not the place to carry it. The
    // failure is the shared git-read one (SYO-GIT, exit 2), and the load that
    // raised it reads nothing else: no fall back to the default .git/index, the
    // one move that would turn a refusal into the silent pass M1 closes.
    private static GitReadException Refused(string reason, Exception? innerException = null)
    {
        return new(
            GitReadBreachKind.None,
            $"the inherited {VariableName} is refused: {reason}; the scan reads the index it is handed or refuses, never the default index behind one",
            innerException);
    }
}
