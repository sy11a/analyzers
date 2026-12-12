using System.Diagnostics;
using System.Globalization;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate;

// The trusted /usr/bin/find the gate's tree checks run (#962, #1220), and
// the contents ownership walk built on it (#1220, #1426). Moved from
// Sy11a.Lint's SandboxBindValidator (#1369 S3-1) so the outside-$HOME
// packages root's trust check (HostPackagesRootTrust) is one
// implementation for sy11a-lint and the arch tool's host packages root
// (ToolHostPackagesRoot).
internal static class TrustedFind
{
    private const string FindPath = "/usr/bin/find";

    // The contents walk of the lint's bound feeds
    // (SandboxBindValidator.CheckContentsOwnership, #1220) as a verdict,
    // shared with the outside-$HOME packages root's trust check
    // (HostPackagesRootTrust, #1426, #1369 S3-1): null when no
    // entry below `candidate` breaks the rule (or it is no directory), else
    // the refusal worded after `named`, the drain failure that caused it,
    // and the entry the find printed (null when the find could not answer).
    // A find that cannot be started is the BuildSandboxException as before.
    internal static ContentsOwnershipFinding? ContentsOwnershipRefusal(string candidate, string named)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (!Directory.Exists(candidate))
        {
            return null;
        }

        IReadOnlyList<string> arguments = ContentsOwnershipArguments(
            candidate, UnixIdentity.EffectiveUserId(), TmpEntryOwnership.OwnPrivateGroupId());
        (string stdout, string stderr, int exitCode, Exception? drainFailure) = Run(
            arguments,
            $"{named} cannot be inspected: find could not be started: ");
        if (drainFailure is not null)
        {
            return new ContentsOwnershipFinding($"{named} cannot be inspected: {drainFailure.Message}", drainFailure, Entry: null);
        }

        string found = stdout.Trim();
        if (found.Length is not 0)
        {
            string entry = found.Split('\n', 2)[0].Trim();
            return new ContentsOwnershipFinding(
                $"{named} holds an entry another account owns or can write to: {ShownText.Neutralise(entry)}", Failure: null, entry);
        }

        if (exitCode is 0)
        {
            return null;
        }

        return new ContentsOwnershipFinding(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{named} cannot be inspected: find exited {exitCode}: {stderr.Trim()}"),
            Failure: null,
            Entry: null);
    }

    // The find expression of the contents walk: below the candidate
    // (-mindepth 1), an entry is printed when its owner is neither
    // `ownUid` nor root, or when it is no link and every account may write
    // to it, or its group may and the group is not `privateGroupId` (the
    // group-write bit is refused outright when the user has no private
    // group). The first hit ends the walk. The owner and the group are
    // matched by -uid and -gid: they are strictly numeric, whereas -user
    // and -group look a name up first (an account named like a number
    // wins, and each lookup can stall on a slow directory service).
    internal static IReadOnlyList<string> ContentsOwnershipArguments(string candidate, uint ownUid, uint? privateGroupId)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        string own = ownUid.ToString(CultureInfo.InvariantCulture);
        List<string> groupWrite = ["-perm", "-0020"];
        if (privateGroupId is { } gid)
        {
            groupWrite.AddRange(["!", "-gid", gid.ToString(CultureInfo.InvariantCulture)]);
        }

        return
        [
            candidate, "-mindepth", "1",
            "(",
                "(", "!", "-uid", own, "!", "-uid", "0", ")",
                "-o",
                "(", "!", "-type", "l", "(", "-perm", "-0002", "-o", "(", .. groupWrite, ")", ")", ")",
            ")",
            "-print", "-quit",
        ];
    }

    // The process half every find user shares - the lint's seed copy
    // (SandboxBindValidator.FindZeroSeparated), its type walks and the
    // contents walk above: starts find,
    // reads its stdout to the end (the entry list can exceed the pipe
    // buffer) with stderr drained alongside so neither pipe can block
    // find, and hands back the raw readings; the caller turns the
    // failures into the fail-closed BuildSandboxException.
    // `startFailure` is the caller's own message prefix for a find that
    // cannot be started (each side's refusal shape is its pinned
    // contract); every later failure comes back in the tuple for the
    // caller to word.
    internal static (string Stdout, string Stderr, int ExitCode, Exception? DrainFailure) Run(IReadOnlyList<string> arguments, string startFailure)
    {
        ProcessStartInfo startInfo = FindStartInfo(arguments);
        string stderr = string.Empty;
        Exception? drainFailure = null;
        using ManualResetEventSlim drained = new(initialState: false);
        using Process process = new() { StartInfo = startInfo };
        try
        {
            _ = process.Start();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            throw new BuildSandboxException(startFailure + ex.Message, ex);
        }

        // The drain starts (synchronously) before the stdout read, so neither pipe can block find.
        _ = DrainStderrAsync();
        string stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        drained.Wait(CancellationToken.None);
        return (stdout, stderr, process.ExitCode, drainFailure);

        // Joins the synchronous flow without waiting on a task: the stderr
        // drain task is assigned from ReadToEndAsync and awaited in this one
        // context, the text is copied out for the tuple, and `drained` is
        // set in `finally` so Run's event Wait always returns.
        async Task DrainStderrAsync()
        {
            try
            {
                Task<string> stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
                stderr = await stderrTask.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                drainFailure = ex;
            }
            finally
            {
                drained.Set();
            }
        }
    }

    // The start of the trusted find (#1220): the absolute program, the
    // arguments through ArgumentList, both output pipes redirected, and
    // the interpreter class stripped from the child's own environment
    // (GitEnvironment.StripInterpreter, #1042): find is a dynamically
    // linked program, so an inherited LD_PRELOAD or LD_LIBRARY_PATH
    // would load a library of the caller's choosing into the walk whose
    // answer decides the bind. PATH stays inherited: the program is
    // named by its absolute path and find runs no other program here.
    internal static ProcessStartInfo FindStartInfo(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        ProcessStartInfo startInfo = new(FindPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        GitEnvironment.StripInterpreter(startInfo);
        return startInfo;
    }
}
