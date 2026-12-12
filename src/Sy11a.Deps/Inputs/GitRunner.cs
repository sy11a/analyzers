using System.Text;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Deps.Inputs;

// The read-only git runner of the gate (case 0011 R-005): the one way the
// gate talks to git. The argument list is checked against a closed list
// before git starts, so a command that writes never reaches it; the run
// itself is the gate's shared bounded runner (BoundedGit), which resolves
// git's full path (#794), runs it under a deadline and a cap, and kills
// the tree on a breach. This runner's own words — the forced `-c` pair,
// the optional locks and the fetch entry's own environment — go on that
// start as the runner's typed options: the transport of the run
// (Transport), the forced pair (ExtraConfig) and the two environment
// words (ExtraEnvironment).
internal static class GitRunner
{
    // The argument lists the gate may run, exactly as they are written
    // here. Every one of them reads; the object reads of the later slices
    // join this list. The `scan` reads (slice 1.5) are here too: the
    // origin remote's resolved url, the local origin HEAD symref, the
    // absolute git dir of a repository with no origin, and the one
    // network read of the fleet — `ls-remote --symref origin HEAD`,
    // which only the fetch shape of `RunAsync` starts (see there).
    private static readonly IReadOnlyList<IReadOnlyList<string>> _allowedArguments =
    [
        ["rev-parse", "--show-toplevel"],
        ["remote", "get-url", "origin"],
        ["symbolic-ref", "refs/remotes/origin/HEAD"],
        ["rev-parse", "--absolute-git-dir"],
        ["ls-remote", "--symref", "origin", "HEAD"],
    ];

    // The cap of one answer: the reads here are one path, one url, one
    // ref name or the two lines an ls-remote answers — a few hundred
    // bytes at most — so 64 KiB is generous, and a git that writes more
    // is refused (the bounded runner's own answer to a breach) instead
    // of buffered whole.
    private const long MaxOutputBytes = 64L * 1024;

    // The longest deadline a run may name (#1229): a bound far above it
    // (TimeSpan.MaxValue, say) is in effect no bound at all, so it is
    // refused before git starts. The one network read passes 120 s.
    internal static readonly TimeSpan MaxDeadline = TimeSpan.FromMinutes(10);

    // The one run of the runner (R-005): the argument list is checked
    // against the closed list before git starts, so a command that
    // writes never reaches it, and the entry says which of the two
    // shapes the run takes. The local read passes `allowFetch: false`
    // and no deadline of its own - the bounded runner's default bounds
    // it. The one command the gate runs that reaches the network on
    // purpose (case 0011 R-063, `scan`'s ref resolution) — `ls-remote
    // --symref origin HEAD`, one call per remote — passes
    // `allowFetch: true` and the deadline that bounds it - a positive
    // one, or the run is refused before git starts: a remote that
    // does not answer must not hold the scan. That bool is the run's
    // transport (Transport): the run that may dial takes the
    // environment that allows the fetch, so the https transport the
    // remote needs is allowed (https alone — the environment narrows
    // GIT_ALLOW_PROTOCOL to it, so a remote over ssh or the filesystem
    // is refused, fail closed, not dialed).
    //
    // The runner's own words travel as the options' typed words, and
    // they land after the shared environment and the pinned locale — so
    // the environment's strip of the inherited GIT_* words cannot take
    // them — and before the arguments, so the forced `-c` pair still
    // precedes the subcommand.
    //
    // The forced pair - core.fsmonitor=false - is ahead of the
    // subcommand, so the .git/config of the checkout — a file of the
    // code under review — cannot override it: no fsmonitor command is
    // started on the index's behalf. The shared list of the runner
    // carries the same pair, and the runner keeps one copy of a pair it
    // already has, so the command line names it once. The untracked
    // cache is off by the bounded runner's own read pairs, so one pair
    // is enough here.
    //
    // The local entries keep the bounded runner's own environment, which
    // is the `Apply` this runner used to make for itself.
    //
    // No optional locks: a read takes none of the repository's optional
    // locks. The system config is not the checkout's either. The user's
    // global config no longer reaches a local read (#1446: the shared
    // environment sets GIT_CONFIG_GLOBAL=/dev/null, so a config a sandbox
    // could write outside $HOME is never read), a global safe.directory
    // with it, so a checkout owned by another user is refused; the fetch
    // keeps the one in $HOME (the fetch environment of GitEnvironment). The
    // NOSYSTEM word below repeats the shared one and stays as a layer.
    public static async Task<GitResult> RunAsync(
        string workingDirectory, IReadOnlyList<string> arguments, bool allowFetch, TimeSpan? deadline, CancellationToken ct)
    {
        EnsureBoundedDeadline(allowFetch, deadline);

        // R-005: the list is exact, and a command that is not on it is
        // refused before git starts (see `EnsureAllowed`).
        EnsureAllowed(arguments);

        // The run behind the entry: the bounded runner (BoundedGit)
        // starts git, pumps both pipes and waits for the exit under its
        // own deadline and its caps — a git that outlives the deadline
        // or grows past a cap is killed with its tree. `deadline` is
        // the fetch's own bound (the local reads pass null and take the
        // bounded runner's default), and a run the runner refuses — a
        // git that could not start, a breach, a read that failed — is an
        // answer of the runner, not a crash of the tool: exit code -1
        // with the reason, like a git that could not be started.
        BoundedGit.GitRunOptions options = new(MaxOutputBytes, deadline)
        {
            Transport = allowFetch ? GitTransport.FetchAllowed : GitTransport.LocalOnly,
            ExtraConfig = [new("core.fsmonitor", "false")],
            ExtraEnvironment =
            [
                new("GIT_OPTIONAL_LOCKS", "0"),
                new("GIT_CONFIG_NOSYSTEM", "1"),
            ],
        };

        BoundedGit.GitRun run;
        try
        {
            run = await BoundedGit.RunAsync(workingDirectory, arguments, options, ct).ConfigureAwait(false);
        }
        catch (GitReadException ex)
        {
            return new GitResult(-1, string.Empty, ex.Message);
        }

        // The two streams as this runner read them before: UTF-8 with a
        // replacement for a byte that is not, and the bounded runner's
        // note on a stderr it kept only a part of.
        //
        // The stderr is the run's own sanitised text (m6): every
        // control character, backtick and backslash of git's own text
        // escaped, so the repository cannot forge a line of the report
        // the reason reaches - and the note behind it, when the runner
        // kept only a part of what git wrote.
        return new GitResult(
            run.ExitCode,
            Encoding.UTF8.GetString(run.Output.Span),
            run.SanitisedError);
    }

    // The deadline of a run, checked before git is resolved or started.
    // A network git never runs without a positive bound: no deadline at
    // all, a deadline of zero, a negative one and the infinite timeout are
    // all refused. A local read takes no deadline of its own and is bound
    // by the bounded runner's default. A deadline above the longest one is
    // no bound (#1229) and is refused, for a local read too.
    private static void EnsureBoundedDeadline(bool allowFetch, TimeSpan? deadline)
    {
        if (allowFetch && (deadline is null || deadline <= TimeSpan.Zero))
        {
            throw new ArgumentException("a run that may reach the network needs a positive deadline", nameof(deadline));
        }

        if (deadline is null || deadline <= MaxDeadline)
        {
            return;
        }

        throw new ArgumentException(
            "a run's deadline is at most 10 minutes (MaxDeadline); a longer one is in effect no bound", nameof(deadline));
    }

    // R-005: the list is exact. A command or an option that is not on it
    // is refused before git starts, and the refusal is a
    // GitCommandRefusedException, so a caller can tell it from a git that
    // ran and failed.
    internal static void EnsureAllowed(IReadOnlyList<string> arguments)
    {
        foreach (IReadOnlyList<string> allowed in _allowedArguments)
        {
            if (MatchesExactly(allowed, arguments))
            {
                return;
            }
        }

        throw new GitCommandRefusedException(
            "git " + string.Join(' ', arguments) + " is not an allowed command: the gate runs read-only git commands only (R-005)");
    }

    private static bool MatchesExactly(IReadOnlyList<string> allowed, IReadOnlyList<string> arguments)
    {
        if (allowed.Count != arguments.Count)
        {
            return false;
        }

        for (int i = 0; i < allowed.Count; i++)
        {
            if (!string.Equals(allowed[i], arguments[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
