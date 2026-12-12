using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Sy11a.Gate.GitProcess;

// The repository root that owns a directory (#794): the shared
// `git rev-parse --show-toplevel` probe of the arch, lint and test
// gates, held once so the three cannot drift. `Resolve` (the probe of
// a caller that passes its own current directory) falls back to the
// directory itself on every answer that names no root and is no
// refusal: a subfolder, an untracked target and an unpacked tarball are
// their own root. A refused probe (no trusted git, a start failure, a
// timeout, a .git git refused) is no answer at all, and `Resolve`
// answers null for it instead of a root git never confirmed (#1219 item
// 5: the catalog does). A caller that wants the refusal's own text
// asks the probe itself (`ShowToplevel`) and refuses instead.
// The probe itself answers in the three shapes of `GitProbeResult`: the
// root it named, "there is no repository here" and the refusal that
// says why the answer could not be had.
// The entry point for a gate's TARGET is
// `TargetRepositoryRoot.Resolve` in the Gate component (#881): it
// finds the root LEXICALLY from the spelled path and refuses a
// target named through a folder link inside the repository, so a
// link planted in the checkout cannot move the repository root -
// and with it the boundary of every link walk (#794) - outside the
// repository. It probes git from that root through `ShowToplevel`,
// passed in as a delegate by the calling CLI.
public static class GitRepositoryRoot
{
    // The words of the root probe: `git rev-parse --show-toplevel`.
    private static readonly string[] _toplevelArguments = ["rev-parse", "--show-toplevel"];

    // The repository root of the directory the cwd caller runs in, or
    // null when the probe refused: the fallback of a directory that is no
    // repository stays, the refusal of a probe that could not run does
    // not (#1219 item 5) - "no answer" is a refusal and never a
    // fallback, because a root git never confirmed is no root at all. A
    // caller that wants the refusal's own text asks `ShowToplevel`
    // itself.
    public static string? Resolve(string directory)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return directory;
        }

        GitProbeResult probe = ShowToplevel(directory);
        if (probe.Refusal is not null)
        {
            // A refused probe named no root and no fallback: there is
            // nothing to report but the refusal itself, which
            // `ShowToplevel` hands to the caller that wants its text.
            return null;
        }

        return probe.Root ?? directory;
    }

    // `git rev-parse --show-toplevel` from `directory`, as the three
    // answers the probe can give (GitProbeResult): the root it named
    // (Toplevel), "there is no repository here" (NoRepository - git ran
    // and said so), and the refusal that says why the answer could not
    // be had (Refused - no trusted git, a start failure, a timeout, a
    // .git git refused). A non-zero exit is split by git's own words
    // (m10): the one that STARTS with "fatal: not a git repository"
    // keeps the caller's fallback, and every other failure is a
    // refusal that carries git's own text - a malformed config or a
    // dubious ownership is a .git git refused, and the root of such a
    // checkout is a root git never confirmed. The caller decides what
    // each answer means; the probe itself decides nothing. Public for
    // `TargetRepositoryRoot.Resolve`, the #881 target resolver, which
    // receives it as its git probe.
    public static GitProbeResult ShowToplevel(string directory)
    {
        // Git runs by its full path, resolved from the absolute PATH
        // entries outside this repository (GitExecutable): a bare `git`
        // would let the platform's search pick a planted executable.
        SandboxProgramResolution git = GitExecutable.ResolveTrusted(directory);
        if (git.Path is not { } gitPath)
        {
            // #1219 item 5: no trusted git is a REFUSAL and not "there is
            // no repository here": the two are told apart, so a caller can
            // refuse the target instead of auditing it against a lexical
            // root. The refusal carries the text of the ownership check
            // that refused the program, or the not-found wording when no
            // trusted PATH entry holds git at all.
            return GitProbeResult.Refused(
                git.Refused ?? "git was not found on an absolute PATH entry outside the repository");
        }

        try
        {
            return RunProbe(gitPath, directory);
        }
        catch (InvalidOperationException) { return GitProbeResult.Refused(CouldNotStart); }
        catch (Win32Exception) { return GitProbeResult.Refused(CouldNotStart); }
        catch (PlatformNotSupportedException) { return GitProbeResult.Refused(CouldNotStart); }
        catch (IOException) { return GitProbeResult.Refused(CouldNotStart); }
    }

    // The probe run itself: the git of the trusted PATH, started from
    // the directory the caller named, and the answer of the run. The
    // run is the shared one-shot run of the gate's synchronous git
    // probes (RunOneShot below): both pipes are pumped from the start -
    // a git that writes more than a pipe holds cannot block on it - the
    // stdout is capped at ProbeOutputCap, the stderr is kept to its
    // first ProbeErrorCap bytes and drained up to ProbeErrorCeiling,
    // and past the deadline or a cap the tree is killed and the probe
    // refused.
    private static GitProbeResult RunProbe(string gitPath, string directory)
    {
        BoundedChildCore.ChildRun run = GitRepositoryRoot.RunOneShot(
            gitPath,
            directory,
            _toplevelArguments,
            ProbeOutputCap,
            ProbeErrorCap,
            ProbeErrorCeiling,
            _probeDeadline);
        if (run.Failure is { } failure)
        {
            return GitProbeResult.Refused(FailureText(failure));
        }

        if (run.ExitCode is not 0)
        {
            return FailedRun(run.ErrorOutput.Span, run.ErrorTruncated);
        }

        string output = Encoding.UTF8.GetString(run.Output.Span).Trim();
        return output.Length is 0 ? GitProbeResult.NoRepository() : GitProbeResult.Toplevel(output);
    }

    // The one bounded one-shot run every synchronous git probe of the
    // gate starts (the root probe above, and GitPathCase's read of
    // core.ignorecase): the trusted git by its full path, started from
    // the directory the caller named, the environment of the shared
    // list (GitEnvironment), the message locale pinned to the English
    // of the C locale - a translated answer would be read as a refusal,
    // and the words a caller matches would never come - and the bounded
    // core under the caller's command, caps and deadline. A caller that
    // can await runs BoundedGit instead.
    internal static BoundedChildCore.ChildRun RunOneShot(
        string gitPath,
        string directory,
        IReadOnlyList<string> arguments,
        long outputCap,
        long errorCap,
        long errorCeiling,
        TimeSpan deadline)
    {
        ProcessStartInfo startInfo = new(gitPath)
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        GitEnvironment.Apply(startInfo, directory);

        // The probe reads git's own words (one of them tells "there is
        // no repository here" from a refusal), so the messages are
        // pinned to one language - the English of the C locale, as the
        // bounded runner pins them (BoundedGit.PinMessageLocale): a
        // translated "not a git repository" would be read as a refusal,
        // and a directory that is no repository would be refused
        // instead of answered.
        BoundedGit.PinMessageLocale(startInfo);

        return BoundedChildCore.Run(new BoundedChildCore.ChildRunOptions(
            startInfo,
            "git " + string.Join(' ', arguments),
            "git",
            outputCap,
            errorCap,
            errorCeiling,
            deadline));
    }

    // The refusal of a probe the core refused: the probe's own words for
    // a start that failed and a deadline that passed, as they were, and
    // the core's sanitised message for a cap that was crossed or a read
    // that failed.
    private static string FailureText(BoundedChildCore.ChildFailure failure)
    {
        return failure.Kind switch
        {
            BoundedChildCore.ChildFailureKind.StartFailed => CouldNotStart,
            BoundedChildCore.ChildFailureKind.InputCloseFailed => CouldNotStart,
            BoundedChildCore.ChildFailureKind.TimedOut => DidNotAnswer,
            BoundedChildCore.ChildFailureKind.OutputDidNotClose => DidNotAnswer,
            _ => failure.Message,
        };
    }

    // The answer of a run that answered with a failure: git's own
    // stderr says which failure it is (m10). The words are read from
    // the FIRST line of the stderr, which is where git writes them:
    // "fatal: not a git repository ..." is the directory that is no
    // repository - the caller's own fallback, as it was - and every
    // other failure is a REFUSAL that carries git's own words: a
    // malformed config or a dubious ownership is a .git git refused,
    // and such a probe never falls back to a lexical root.
    // The words must be the FIRST words of the stderr: git echoes
    // config values and paths in other fatal messages, so a hostile
    // .git/config could plant them in the middle of a refusal - and a
    // refusal read as "there is no repository here" is a repository
    // root the gate never had.
    // The stderr is the bytes the core kept (its first ProbeErrorCap
    // bytes): the text a report may carry is their escaped form
    // (GitStderrSanitiser - a control character, a backtick and a
    // backslash are written in their escaped form, so the repository
    // cannot forge a line, an escape or a code span in the report),
    // and a text either cap cut carries the note of the cap that cut it
    // - the same rule as a run's report (BoundedGit.GitRun.SanitisedText)
    // - so a refusal never shows a part as the whole.
    private static GitProbeResult FailedRun(ReadOnlySpan<byte> stderr, bool truncated)
    {
        string refusal = BoundedGit.GitRun.SanitisedText(stderr, truncated);
        return refusal.StartsWith(NotARepository, StringComparison.Ordinal)
            ? GitProbeResult.NoRepository()
            : GitProbeResult.Refused(refusal.Length is 0 ? SaidNothing : refusal);
    }

    // The bounds of the probe: a root path is short, so 64 KiB of stdout
    // is far above any real answer; the stderr is kept to the 64 KiB the
    // runner keeps of a git's stderr and drained up to 1 MiB, past which
    // a git that never stops writing is killed as a breach.
    private const long ProbeOutputCap = 64 * 1024;

    private const long ProbeErrorCap = BoundedGit.StderrCapBytes;

    private const long ProbeErrorCeiling = 1024 * 1024;

    // The deadline of the probe: a git that hangs on the probe must not
    // hold the gate.
    private static readonly TimeSpan _probeDeadline = TimeSpan.FromSeconds(5);

    // The refusal texts of the probe's own failures: they name what the
    // probe could not do, and the caller reports the text it carries.
    private const string CouldNotStart = "git could not be started";

    // The deadline of the probe (_probeDeadline above), in words:
    // a git that hangs on the probe must not hold the gate.
    private const string DidNotAnswer = "git did not answer the repository-root probe within 5 seconds";

    // The words git writes FIRST when the directory it was asked about
    // is no repository: "fatal: not a git repository (or any of the
    // parent directories): .git", in the C locale the probe pins above.
    // They are the one answer of a non-zero exit that is not a
    // refusal, and they are read at the start of the stderr only: the
    // words somewhere in it are a value of the config or a path of the
    // checkout, not git's answer.
    // The phrase is plain ASCII, so the escaped text carries it as git
    // wrote it.
    private const string NotARepository = "fatal: not a git repository";

    // The refusal of a probe that failed without saying why: the exit
    // code was not zero and git wrote nothing at all, so the gate's own
    // words are the reason.
    private const string SaidNothing = "git failed the repository-root probe without saying why";
}
