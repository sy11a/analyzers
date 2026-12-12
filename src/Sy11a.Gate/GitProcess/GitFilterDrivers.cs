using System.Globalization;
using System.Text;

namespace Sy11a.Gate.GitProcess;

// The #911 half of the gate's git environment: the repository under check
// names a filter driver in .gitattributes (or .git/info/attributes) —
// `* filter=x` — and defines its program in the repository's config or a
// file that config includes: filter.x.clean, filter.x.smudge or
// filter.x.process. Every git that hashes the working tree (a diff
// against a commit, add -N) feeds the clean program the work-tree form of
// a stat-dirty file, and git archive feeds the smudge program the stored
// blob for the work-tree form — a program of the code under review,
// started by the gate (#911). No fixed `-c` list closes the class: the
// driver name is a word of the repository (r1 m1), so the names are read
// first, without running anything, and each name is then neutralized by
// four `-c` settings that a command line always wins over the files:
// - clean, smudge and process empty: git uses a filter with no program as
//   a no-op passthru — and a failing program too, once required is false —
//   so the blob is hashed and archived as stored, never converted
//   (gitattributes(5): "A missing filter driver definition in the config,
//   or a filter driver that exits with a non-zero status, is not an error
//   but makes the filter a no-op passthru"; a process filter takes
//   precedence over clean and smudge, so it is emptied too).
// - required false: the failure of a program can never be fatal to the
//   read (filter.<driver>.required, gitattributes(5)).
// A name that holds `=` fits no `-c` setting — git splits the value
// at its first `=`, which would set the driver's program instead of
// emptying it — so the read fails closed rather than run that driver.
// A name or a value that is not valid UTF-8 is the same gap — a lenient
// decoder would hand back U+FFFD, whose -c settings defuse a driver the
// config never named — so the read decodes strictly and fails closed on
// it.
// Not `cat` as a pass-through value for clean and smudge: git resolves
// that on PATH itself, a lookup GitExecutable's exclusions never see, so
// a planted one would run — the R-005 rule GitEnvironment's askpass note
// states. Not --attr-source either: it only points the attribute read at
// another tree's .gitattributes (git 2.40+), while .git/info/attributes
// is still read, and it says nothing about the config side.
public static class GitFilterDrivers
{
    private const string FilterPrefix = "filter.";

    private const string ReadLabel = "git config --null --get-regexp ^filter\\.";

    // The cap of the config read: a repository's filter settings are a
    // few lines, so 16 MiB says every real config and refuses a flood.
    private const long MaxConfigBytes = 16L * 1024 * 1024;

    // Git config subsection names are raw bytes and --null prints them
    // unquoted, so the read decodes them strictly: bytes that are not
    // valid UTF-8 fail the read instead of coming back as U+FFFD, whose
    // -c settings would name a driver other than the config's.
    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // The `-c` settings that neutralize every filter driver the
    // repository's config names, for a caller to put in front of the
    // subcommand that hashes or converts the working tree. The names are
    // read by `git config --null --get-regexp ^filter\.` through
    // GitEnvironment.Apply — the read itself gets the gate's full
    // environment (no transport, no hook, no inherited GIT_*), resolves
    // the config's includes itself and runs no program; git config exits
    // 1 when nothing matches, which is the empty answer, not a failure.
    // A read that fails is an IOException for the caller to fail closed
    // with, never a silent skip: the hashing or converting call it guards
    // must not run un-neutralized.
    // The git of the read is the bounded runner's own: it resolves it for
    // every start (GitExecutable.ResolveTrusted, the ownership check on
    // the answer), and no caller hands in a git path — a path of a
    // caller's would be a git the ownership check never saw.
    // gitDirectory: a bare, gate-owned repository named by GIT_DIR, set
    // after GitEnvironment's strip of every inherited GIT_* word, so git
    // does no discovery of it and safe.bareRepository=explicit cannot
    // refuse it; null leaves the repository to discovery from
    // repositoryRoot.
    public static async Task<IReadOnlyList<string>> NeutralizingArgumentsAsync(
        string repositoryRoot, string? gitDirectory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        string standardOutput = await RunReadAsync(repositoryRoot, gitDirectory, cancellationToken).ConfigureAwait(false);

        return SettingsFor(DriverNames(standardOutput));
    }

    // The driver names of the read's output, deduplicated and ordered by
    // the comparison that matters: the subsection between `filter.` and
    // the last dot is the driver name — it may itself hold dots — and it
    // is case-sensitive in git config, so the names are kept exactly as
    // git printed them — which holds only because the read decodes
    // strictly: a name that is not valid UTF-8 fails the read before it
    // could reach here mangled as U+FFFD.
    private static List<string> DriverNames(string standardOutput)
    {
        List<string> names = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (string record in standardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            // A record is `key\nvalue`; only the key names the driver, and
            // a value may span lines, so the split is at the first newline.
            int newline = record.AsSpan().IndexOf('\n');
            string key = newline < 0 ? record : record[..newline];

            int lastDot = key.AsSpan().LastIndexOf('.');
            if (!key.StartsWith(FilterPrefix, StringComparison.Ordinal) || lastDot < FilterPrefix.Length)
            {
                continue;
            }

            string name = key[FilterPrefix.Length..lastDot];

            // git splits a `-c` value at its first '=': such a name cannot be neutralized, so fail closed.
            if (name.Contains('=', StringComparison.Ordinal))
            {
                throw new IOException(
                    $"git config: filter driver name \"{name}\" holds '=', which a -c setting cannot carry; the gate does not run git on this repository");
            }

            if (seen.Add(name))
            {
                names.Add(name);
            }
        }

        names.Sort(StringComparer.Ordinal);
        return names;
    }

    // The four settings that defuse one driver, for every name: the three
    // programs empty and the required flag off.
    private static List<string> SettingsFor(List<string> names)
    {
        List<string> settings = [];
        foreach (string name in names)
        {
            settings.Add($"filter.{name}.clean=");
            settings.Add($"filter.{name}.smudge=");
            settings.Add($"filter.{name}.process=");
            settings.Add($"filter.{name}.required=false");
        }

        return settings;
    }

    // The one git of the read, through the bounded runner (BoundedGit):
    // both streams drained while it runs (a full pipe would block it),
    // the whole tree killed on cancellation, a deadline and a cap on the
    // answer. Exit 1 is git config's "no match": the config names no
    // filter driver and the answer is empty. Any other non-zero exit is a
    // failure of the gate's read, and so is a read the runner refused
    // (git could not start, a breach of the deadline or a cap): an
    // IOException, never a silent skip.
    private static async Task<string> RunReadAsync(
        string repositoryRoot, string? gitDirectory, CancellationToken cancellationToken)
    {
        string[] arguments = ["config", "--null", "--get-regexp", "^filter\\."];
        BoundedGit.GitRunOptions options = new(MaxConfigBytes, Deadline: null)
        {
            // The pin is applied after the environment is built, which
            // strips an inherited GIT_DIR.
            PinRepositoryPath = gitDirectory,
        };

        BoundedGit.GitRun run;
        try
        {
            run = await BoundedGit.RunAsync(repositoryRoot, arguments, options, cancellationToken).ConfigureAwait(false);
        }
        catch (GitReadException ex)
        {
            throw new IOException($"{ReadLabel}: could not be run: {ex.Message}", ex);
        }

        // stdout is decoded only here, after the exit: the runner hands
        // back raw bytes, so a git with more than a pipe's worth left to
        // write is drained to its end first - a strict reader would fault
        // on the first bad chunk and stop draining - and the strict decode
        // below is the fail-closed IOException.
        string stdoutText;
        try
        {
            stdoutText = _strictUtf8.GetString(run.Output.Span);
        }
        catch (DecoderFallbackException ex)
        {
            throw new IOException(
                $"{ReadLabel}: the filter config holds bytes that are not valid UTF-8 (a driver name or value); the gate does not run git on this repository",
                ex);
        }

        if (run.ExitCode is 1)
        {
            return string.Empty;
        }

        if (run.ExitCode is not 0)
        {
            // The stderr of the run, as the failure names it: the run's
            // own sanitised text (m6) - every control character,
            // backtick and backslash of git's own text escaped, so the
            // repository cannot forge a line of the failure - and the
            // runner's note behind it, when the runner kept only a part
            // of what git wrote.
            throw new IOException(string.Create(
                CultureInfo.InvariantCulture,
                $"{ReadLabel} failed (exit {run.ExitCode}): {FormatStderr(run.SanitisedError)}"));
        }

        return stdoutText;
    }

    private static string FormatStderr(string stderrText)
    {
        string trimmed = stderrText.Trim();
        return string.IsNullOrEmpty(trimmed) ? "<empty>" : trimmed;
    }
}
