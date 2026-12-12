using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Sy11a.Gate;

namespace Sy11a.Deps.Inputs;

// Reads the installed platform of the dotnet that runs the tool (case 0011
// R-060): `--list-runtimes` and then `--list-sdks` against the root
// `DotnetRoot.Resolve` named — the root the report names too, plan ruling
// "Which platform `host` reads". Every way the reads can go wrong — the
// executable not there, a command that outlives its deadline, a non-zero
// exit, an empty `--list-runtimes` answer, a line that is not the shape
// dotnet writes, a directory that is not under the root it was asked
// about — is the one `PlatformUnreadableException` naming the command and
// the reason: the gate fails closed, it never guesses a platform from a
// partial listing. An empty `--list-sdks` answer is not one of them: a
// dotnet that exits 0 listing no SDK is a runtime-only install, a
// platform whose SDK list is simply empty (review: 
// 2026-10-26).
internal static class DotnetListing
{
    public static PlatformListing Read(string root, TimeSpan timeout)
        => Read(root, timeout, static delay => Thread.Sleep(delay));

    // `pause` is the wait between two start attempts (ProcessStartRetry,
    // #1222): the real sleep in production, the seam of the busy-file row.
    internal static PlatformListing Read(string root, TimeSpan timeout, Action<TimeSpan> pause)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(pause);

        string executable = DotnetRoot.Executable(root);
        string runtimes = Run(executable, "--list-runtimes", root, timeout, emptyAnswerAllowed: false, pause);
        string sdks = Run(executable, "--list-sdks", root, timeout, emptyAnswerAllowed: true, pause);
        return new PlatformListing(
            root,
            EntriesOf(runtimes, line => FrameworkOf(line, executable + " --list-runtimes", root)),
            EntriesOf(sdks, line => SdkOf(line, executable + " --list-sdks", root)));
    }

    // One listing command, whole or not at all. The command's own text
    // (`<root>/dotnet --list-runtimes`) names it in every failure
    // below, after the reason — the report's cap on the message cannot
    // cut the reason away behind the command's long root — and the
    // root it ran against is the root the report will name.
    private static string Run(
        string executable, string argument, string root, TimeSpan timeout, bool emptyAnswerAllowed, Action<TimeSpan> pause)
    {
        ProcessStartInfo startInfo = CreateStartInfo(executable, argument, root);
        string command = executable + " " + argument;
        using Process process = Start(startInfo, command, pause);
        return Collect(process, command, timeout, emptyAnswerAllowed);
    }

    // The invocation of one listing command: the full path (never the
    // platform's search — see `DotnetRoot`), one entry per argument so a
    // value that looks like an option stays a value, no shell, both pipes
    // redirected, and the working directory the root itself: a
    // `global.json` of the directory the gate runs in must not reach the
    // child. The child's environment is the gate's allowlist (#1246), not
    // only the interpreter strip: every host word outside that list is
    // gone — a `DOTNET_ROOT` pointing at another installation must not
    // move the listing away from the root the gate resolved, and neither
    // must `MSBuildExtensionsPath`, `MSBuildSDKsPath` or a foreign PATH
    // carrying a fake `dotnet` — and the allowlist strips the interpreter
    // class itself (the loader's `LD_PRELOAD`, the shell's `BASH_ENV`,
    // the `CORECLR_*` profiler words, ...): a word planted in the parent
    // must not load code into the child (#1042).
    private static ProcessStartInfo CreateStartInfo(string executable, string argument, string root)
    {
        ProcessStartInfo startInfo = new(executable)
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        startInfo.ArgumentList.Add(argument);
        GateEnvironment.ApplyAllowlist(startInfo, executable);
        return startInfo;
    }

    // A dotnet that cannot be started is the unreadable platform, not a
    // crash of the tool: a root without its executable answers like a
    // command that failed. The start goes through the shared busy-file
    // retry (#1222): a dotnet a forked child still holds open for writing
    // (ETXTBSY) is started again a bounded number of times, each attempt
    // with a fresh Process.
    private static Process Start(ProcessStartInfo startInfo, string command, Action<TimeSpan> pause)
    {
        Process? started;
        try
        {
            started = ProcessStartRetry.Start(startInfo, ProcessStartRetry.SystemStart, pause);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            throw new PlatformUnreadableException($"could not be started: {ex.Message} ('{command}')", ex);
        }

        return started ?? throw new PlatformUnreadableException($"could not be started ('{command}')");
    }

    // Both pipes are drained while dotnet runs — the drains start before
    // the join, so a listing that fills a pipe cannot block dotnet — and
    // every join after dotnet is gone is bounded too (`JoinDrains`): the
    // deadline covers the whole command, output and exit alike. A run
    // past its deadline kills the process tree, not the process alone;
    // each drain joins through its own event set in `finally`, waited
    // only after dotnet is gone.
    private static string Collect(Process process, string command, TimeSpan timeout, bool emptyAnswerAllowed)
    {
        string stdout = string.Empty;
        string stderr = string.Empty;
        Exception? stdoutFailure = null;
        Exception? stderrFailure = null;
        using ManualResetEventSlim stdoutDrained = new(initialState: false);
        using ManualResetEventSlim stderrDrained = new(initialState: false);

        Drain(
            process.StandardOutput,
            stdoutDrained,
            value => stdout = value,
            ex => stdoutFailure = ex);
        Drain(
            process.StandardError,
            stderrDrained,
            value => stderr = value,
            ex => stderrFailure = ex);

        EnforceDeadline(process, command, timeout, stdoutDrained, stderrDrained);
        return Answered(process, command, stdout, stderr, stdoutFailure, stderrFailure, emptyAnswerAllowed);

        // The drain starts through the void `Drain`, and the events
        // do reach the drain task: on the timeout or did-not-close
        // path `Collect` disposes them while an abandoned drain may
        // still call `Set` — harmless, for no wait handle was ever
        // created (`Set` on an un-waited `ManualResetEventSlim`
        // touches no kernel object), and it is the lifetime the code
        // always had. The event is the join, set in `finally` so the caller's
        // Wait always returns; the `using Process` disposes the abandoned
        // reader, whose pending read throws `ObjectDisposedException` — an
        // `InvalidOperationException`, which the filter's clause takes like a
        // read failure. One drain for both pipes, each into its slot.
        static void Drain(
            StreamReader reader,
            ManualResetEventSlim drained,
            Action<string> received,
            Action<Exception> failed)
            => _ = DrainAsync(reader, drained, received, failed);

        static async Task DrainAsync(
            StreamReader reader,
            ManualResetEventSlim drained,
            Action<string> received,
            Action<Exception> failed)
        {
            try
            {
                received(await reader.ReadToEndAsync(CancellationToken.None).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException
                or Win32Exception)
            {
                failed(ex);
            }
            finally
            {
                drained.Set();
            }
        }
    }

    // The deadline after the drains start: the wait for dotnet
    // itself, the kill of a run past it (`Kill`), and the join of
    // the drains with the time the deadline has left
    // (`JoinDrains`) — exit and output alike under the one
    // deadline.
    private static void EnforceDeadline(
        Process process,
        string command,
        TimeSpan timeout,
        ManualResetEventSlim stdoutDrained,
        ManualResetEventSlim stderrDrained)
    {
        Stopwatch clock = Stopwatch.StartNew();
        bool exited = process.WaitForExit(MillisecondsOf(timeout));
        if (!exited)
        {
            Kill(process);
        }

        JoinDrains(exited, command, timeout, clock, stdoutDrained, stderrDrained);
    }

    // The answer of a command that exited in time: a drain that failed, a
    // non-zero exit or — unless the caller allows one — an empty answer
    // is the unreadable platform, and the platform's own stderr names
    // why, as its first line. Only the SDK listing allows an empty
    // answer: a runtime-only install has no SDK to list, while a dotnet
    // that lists no runtime at all is no platform to check.
    private static string Answered(
        Process process,
        string command,
        string stdout,
        string stderr,
        Exception? stdoutFailure,
        Exception? stderrFailure,
        bool emptyAnswerAllowed)
    {
        // A drain that failed is the unreadable platform, stdout's before
        // stderr's: the platform's own failure names why.
        Exception? failure = stdoutFailure ?? stderrFailure;
        if (failure is not null)
        {
            throw new PlatformUnreadableException($"could not be read: {failure.Message} ('{command}')", failure);
        }

        if (process.ExitCode is not 0)
        {
            throw ExitFailure(command, process.ExitCode, FirstLine(stderr));
        }

        if (!emptyAnswerAllowed && stdout.Trim().Length is 0)
        {
            throw new PlatformUnreadableException($"answered nothing: '{command}'");
        }

        return stdout;
    }

    // The failure of a non-zero exit: the code, the platform's own
    // first stderr line when it wrote one, and the command — the
    // reason leads, so the report's cap on the message cannot cut it
    // away behind the command's long root.
    private static PlatformUnreadableException ExitFailure(string command, int exitCode, string reason)
    {
        if (reason.Length is 0)
        {
            return new PlatformUnreadableException(string.Create(
                CultureInfo.InvariantCulture, $"exited with code {exitCode}: '{command}'"));
        }

        return new PlatformUnreadableException(string.Create(
            CultureInfo.InvariantCulture, $"exited with code {exitCode}: {reason} ('{command}')"));
    }

    // The first line of the platform's own stderr, trimmed: the reason of
    // a failed command is the line it starts with, and the rest of a long
    // complaint is noise the report does not need.
    private static string FirstLine(string text)
    {
        string[] parts = text.Split('\n', 2, StringSplitOptions.None);
        return parts[0].Trim();
    }

    // The kill of a run past its deadline: the tree, not the process
    // alone — dotnet may have a child of its own holding the pipes — and
    // a kill that fails is not a second failure on top of the timeout.
    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
    }

    // The join of the two drains after dotnet is gone: each event is
    // waited on with only the time the deadline has left
    // (`DrainedWithin`), so a grandchild holding a pipe or a tree kill
    // that failed cannot hang the run — a wait that runs out is the
    // unreadable platform. The deadline's own failure is thrown first:
    // a command that overran is the cause, the drains not closing its
    // consequence.
    private static void JoinDrains(
        bool exited,
        string command,
        TimeSpan timeout,
        Stopwatch clock,
        ManualResetEventSlim stdoutDrained,
        ManualResetEventSlim stderrDrained)
    {
        bool closed = DrainedWithin(stdoutDrained, clock, timeout) && DrainedWithin(stderrDrained, clock, timeout);
        if (!exited)
        {
            throw new PlatformUnreadableException(string.Create(
                CultureInfo.InvariantCulture, $"timed out after {timeout.TotalSeconds} seconds: '{command}'"));
        }

        if (closed)
        {
            return;
        }

        throw new PlatformUnreadableException(string.Create(
            CultureInfo.InvariantCulture,
            $"output did not close within {timeout.TotalSeconds} seconds: '{command}'"));
    }

    // The deadline as `WaitForExit` takes it: clamped to the int range and
    // away from the negative, which would mean "no deadline at all".
    private static int MillisecondsOf(TimeSpan timeout)
        => (int)Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue);

    // The join of one drain, bounded by the time the deadline has left:
    // a kill that failed or a grandchild still holding the pipe must not
    // turn the wait into a hang, so a wait that runs out is the
    // unreadable platform like a command that outlived its deadline.
    private static bool DrainedWithin(ManualResetEventSlim drained, Stopwatch clock, TimeSpan timeout)
        => drained.Wait(LeftMilliseconds(clock, timeout), CancellationToken.None);

    // The deadline's time left, clamped the way `WaitForExit` takes it.
    private static int LeftMilliseconds(Stopwatch clock, TimeSpan timeout)
        => (int)Math.Clamp((timeout - clock.Elapsed).TotalMilliseconds, 0, int.MaxValue);

    // The listing as parsed entries, one per line in the order dotnet
    // wrote them; the factory is the parse of one line, `FrameworkOf`
    // for the runtimes and `SdkOf` for the SDKs.
    private static IReadOnlyList<T> EntriesOf<T>(string output, Func<string, T> of)
    {
        List<T> entries = [];
        foreach (string line in Lines(output))
        {
            entries.Add(of(line));
        }

        return entries;
    }

    // One runtime line, `<Name> <Version> [<dir>]` exactly: three
    // space-separated parts, the third the bracketed directory dotnet
    // installs the version under, spaces inside the brackets included.
    private static InstalledFramework FrameworkOf(string line, string command, string root)
    {
        string[] parts = PartsOf(line, command, 3);
        return new InstalledFramework(parts[0], parts[1], DirectoryOf(parts, command, line, root));
    }

    // One SDK line, `<Version> [<dir>]` exactly: two space-separated
    // parts, the second the bracketed directory dotnet installs the SDK
    // under.
    private static InstalledSdk SdkOf(string line, string command, string root)
    {
        string[] parts = PartsOf(line, command, 2);
        return new InstalledSdk(parts[0], DirectoryOf(parts, command, line, root));
    }

    // The space-split of one listing line into its fixed number of parts:
    // a line with fewer parts, or an empty one among all but the
    // bracketed tail, does not parse — the tail's emptiness `Bracketed`
    // refuses.
    private static string[] PartsOf(string line, string command, int count)
    {
        string[] parts = line.Split(' ', count, StringSplitOptions.None);
        if (parts.Length != count)
        {
            throw Unparseable(command, line);
        }

        for (int i = 0; i < count - 1; i++)
        {
            if (parts[i].Length is 0)
            {
                throw Unparseable(command, line);
            }
        }

        return parts;
    }

    // The directory of the version one parsed line installs: the
    // bracketed tail (the last part) joined under its version (the part
    // before it), judged against the root.
    private static string DirectoryOf(string[] parts, string command, string line, string root)
        => InstalledDirectory(Bracketed(parts[^1], command, line), parts[^2], command, root);

    // The directory inside a listing's brackets; a part without them, or
    // with nothing inside, does not parse.
    private static string Bracketed(string tail, string command, string line)
    {
        if (tail.Length > 2 && tail.StartsWith('[', StringComparison.Ordinal) && tail.EndsWith(']', StringComparison.Ordinal))
        {
            return tail[1..^1];
        }

        throw Unparseable(command, line);
    }

    // The directory of one installed version (<dir>/<version>), judged to
    // lie under the root the gate asked about: a listing whose directory
    // points elsewhere names another installation, and a version that
    // climbs out of its own directory is the same refusal.
    private static string InstalledDirectory(string baseDirectory, string version, string command, string root)
    {
        string directory = Path.Combine(baseDirectory, version);
        if (!IsUnderRoot(directory, root))
        {
            throw new PlatformUnreadableException(
                $"named the directory '{directory}', which is not under the root '{root}': '{command}'");
        }

        return directory;
    }

    // True when a directory the listing named lies under the root the gate
    // asked about: ordinal, and separator-aware — the compare is on the
    // full paths with one directory separator appended to the root, so the
    // root itself and a sibling that shares its prefix do not pass. A
    // relative directory never passes either: dotnet writes absolute ones,
    // and a relative one would resolve against wherever the gate runs.
    private static bool IsUnderRoot(string directory, string root)
    {
        if (!Path.IsPathFullyQualified(directory))
        {
            return false;
        }

        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return full.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    // The failure of one listing line: the command names the run, the
    // line — the platform's own output — says what it answered. The
    // reason leads and the line stays last, so the report's cap on the
    // message cannot cut the reason away behind the command's long root.
    private static PlatformUnreadableException Unparseable(string command, string line)
        => new($"answered a line that does not parse from '{command}': {line}");

    // The listing as lines, trimmed: dotnet writes one line per install,
    // with the platform's own line ending.
    private static List<string> Lines(string output)
    {
        List<string> lines = [];
        foreach (string raw in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            lines.Add(raw.Trim());
        }

        return lines;
    }
}
