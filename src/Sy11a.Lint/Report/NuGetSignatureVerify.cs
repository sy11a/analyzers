using System.ComponentModel;
using System.Diagnostics;
using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// The `dotnet nuget verify` process and the reading of its answer (#1064).
// The verify is the trusted dotnet, the allowlisted environment, async pipe
// pumps, a hard timeout and a kill tree; the answer is split into the two
// answers the gate needs: the verdict about the package's signature and the
// gate's own failure (the tool or its config did not answer).
//
// The verification answers to the config the gate wrote (--configfile) and to
// nothing above the working root: a config file in a parent directory (any user,
// any process) can no longer add a trusted signer, change the signature
// validation mode or move a package source into the answer.
internal static class NuGetSignatureVerify
{
    // The hard bound for one `dotnet nuget verify --all` invocation: the command
    // takes ~0.5 s on this machine; anything longer means it is hanging on
    // something it should not be (network, a wedged child) and the package is
    // refused, not the run.
    internal static readonly TimeSpan VerifyTimeout = TimeSpan.FromSeconds(30);

    // #1368 C4a: how many verifies run at once (PackageSignatureTrust). Each
    // verify is a process of the pinned SDK of its own (a JIT-heavy start, about
    // a hundred MB of memory), and a run sees a handful of analyzer packages
    // (2-8 measured): four at a time takes the phase from the sum of the
    // verifies to about one of them. The processor count keeps a small host
    // from running more verifies than it has cores - each one still has its own
    // hard bound (VerifyTimeout), which an oversubscribed host would eat into;
    // a one-core host verifies one package after the other, as before.
    private const int MaxParallelism = 4;

    internal static int Parallelism => Math.Clamp(Environment.ProcessorCount, 1, MaxParallelism);

    // NuGet's own words about a package's signature. The verify prints them
    // when the signature does not verify ("The package is not signed." -
    // NU3004; "Package signature validation failed." - VerifyCommand_Failed).
    // Any other non-zero exit is the tool's failure, not a verdict about the
    // package: "'<path>' is not a valid package file."
    // (VerifyCommand_PackageIsNotValid) names a package file the verify could not
    // read, so it falls to the gate's failure. The child's UI language is pinned
    // to English (RunAsync), so the words are the same on every host.
    private static readonly string[] _verdictMarkers =
    [
        "not signed",
        "signature validation failed",
    ];

    // `dotnet nuget verify --all <nupkg> --configfile <config>`: integrity and
    // signature-chain check on the package. The arguments go through
    // ProcessStartInfo.ArgumentList, one entry per argument, so no quoting or joining
    // can turn a value into extra switches. The dotnet CLI here does not accept a `--`
    // end-of-options marker for this command ("Unrecognized option '--'"), which is
    // why the nupkg is verified through the absolute copy named `package.nupkg` in the
    // gate's working root: an absolute path starts with '/' or a drive letter and can
    // never be parsed as an option.
    //
    // Same process-runner shape as TrustRoots.RunDotnetAsync (the trusted dotnet, the
    // allowlisted environment, async pipe pumps, hard timeout, kill tree), but a
    // non-zero exit is either the verdict ("signature invalid") or the gate's failure
    // (the tool or its config did not answer), and a timeout is an untrusted verdict
    // in the message.
    //
    // The verification is asked once, always with --configfile (#1064): the pinned
    // SDK's verify takes the option, and a run without it would read the user and
    // the machine-wide configs - whose trustedSigners NuGet honours. A rejected
    // option is therefore the gate's failure, never a verdict about the package.
    public static async Task<VerifyOutcome> RunAsync(string workingDirectory, string dotnetPath, string nupkgPath,
        string configPath, CancellationToken ct)
    {
        ProcessStartInfo startInfo = CreateStartInfo(workingDirectory, dotnetPath, nupkgPath, configPath);

        Process? started;
        try
        {
            started = await ProcessStartRetry.StartAsync(startInfo, ProcessStartRetry.SystemStart, TimeProvider.System, ct).ConfigureAwait(false);
        }
        catch (Win32Exception)
        {
            return VerifyOutcome.GateFailed("dotnet nuget verify could not be started");
        }
        catch (InvalidOperationException)
        {
            return VerifyOutcome.GateFailed("dotnet nuget verify could not be started");
        }
        catch (OperationCanceledException)
        {
            // A cancellation during the pause between start attempts is the same untrusted verdict as one during the wait.
            return VerifyOutcome.Timeout();
        }

        if (started is null)
        {
            return VerifyOutcome.GateFailed("dotnet nuget verify could not be started");
        }

        using Process process = started;
        return await WaitAndReadAsync(process, ct).ConfigureAwait(false);
    }

    // The wait and the reads of one started verify. The run's CancellationToken
    // is linked with the verify's hard timeout (30 s): a caller cancellation fires
    // the same wait cancellation as a timeout. RunAsync keeps its
    // VerifyOutcome.Timeout() shape (an untrusted verdict, not an exception) so a
    // parent that does not care about cancellation sees the same response.
    //
    // Both pipes are read from the start, before the wait (as TrustRoots does): a
    // verify that writes more than a pipe buffer (64 KiB on Linux) would otherwise
    // block on its write, never exit, and turn into the timeout verdict. The reads
    // run under the same bounded token as the wait, so the drain after the exit is
    // bounded too: a read cancelled after the exit (the bound fired while a child of
    // the verify still held a pipe open) is a timeout verdict, not an exception.
    private static async Task<VerifyOutcome> WaitAndReadAsync(Process process, CancellationToken ct)
    {
        using CancellationTokenSource timeout = new(VerifyTimeout);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        CancellationToken token = linked.Token;

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(token);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(token);
        string stdout;
        string stderr;
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            stdout = await stdoutTask.ConfigureAwait(false);
            stderr = await stderrTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillProcessTree(process);
            return VerifyOutcome.Timeout();
        }

        return Answer(process.ExitCode, stdout, stderr);
    }

    private static ProcessStartInfo CreateStartInfo(string workingDirectory, string dotnetPath, string nupkgPath, string configPath)
    {
        ProcessStartInfo startInfo = new(dotnetPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };
        startInfo.ArgumentList.Add("nuget");
        startInfo.ArgumentList.Add("verify");
        startInfo.ArgumentList.Add("--all");
        startInfo.ArgumentList.Add(nupkgPath);
        startInfo.ArgumentList.Add("--configfile");
        startInfo.ArgumentList.Add(configPath);

        GateEnvironment.ApplyAllowlist(startInfo, dotnetPath);
        startInfo.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        return startInfo;
    }

    // The answer of a verify that exited: the exit code turned into one of the two
    // answers (#1064).
    private static VerifyOutcome Answer(int exitCode, string stdout, string stderr)
    {
        if (exitCode is 0)
        {
            return VerifyOutcome.Ok();
        }

        // The split (#1064): NuGet's words about the package's signature are the
        // verdict; every other non-zero exit is the tool's own failure (a config it
        // could not read, an option it does not know, a crash) and never a
        // "signature invalid" line.
        string? verdict = VerdictLine(stdout) ?? VerdictLine(stderr);
        if (verdict is not null)
        {
            return VerifyOutcome.Invalid(verdict);
        }

        string exit = exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string detail = stderr.Trim();
        if (detail.Length is 0)
        {
            detail = stdout.Trim();
        }

        if (detail.Length is 0)
        {
            return VerifyOutcome.GateFailed($"dotnet nuget verify exited {exit}");
        }

        // The CLI rejected the option (its parse error names the option, in every
        // language): the gate's own failure. The verification is not asked again
        // without the option - that run would read the user and the machine-wide
        // configs, whose trustedSigners NuGet honours (#1064).
        if (detail.Contains("--configfile", StringComparison.OrdinalIgnoreCase)
            || stdout.Contains("--configfile", StringComparison.OrdinalIgnoreCase))
        {
            return VerifyOutcome.GateFailed($"dotnet nuget verify does not take --configfile: {FirstLine(detail)}");
        }

        return VerifyOutcome.GateFailed($"dotnet nuget verify exited {exit}: {FirstLine(detail)}");
    }

    // The first line of `text` that carries one of NuGet's verdict words, or null
    // when the text carries none. The words are the ones NuGet prints about a
    // package's signature ("The package is not signed.", "Package signature
    // validation failed.").
    private static string? VerdictLine(string text)
    {
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length is 0)
            {
                continue;
            }

            foreach (string marker in _verdictMarkers)
            {
                if (line.Contains(marker, StringComparison.OrdinalIgnoreCase))
                {
                    return line.Length > 200 ? line[..200] : line;
                }
            }
        }

        return null;
    }

    private static void KillProcessTree(Process process)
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

    private static string FirstLine(string text)
    {
        int newline = text.IndexOfAny(['\r', '\n']);
        string first = newline < 0 ? text : text[..newline];
        return first.Length > 200 ? first[..200] : first;
    }

    // The verify's answer, split into the three answers the gate needs (#1064):
    // the signature verified, the verdict about the package's signature, and the
    // gate's own failure (the tool or its config did not answer). The last one is
    // never a "signature invalid" line.
    internal readonly record struct VerifyOutcome(bool Succeeded, bool TimedOut, bool GateFailure, string? Detail)
    {
        public static VerifyOutcome Ok() => new(Succeeded: true, TimedOut: false, GateFailure: false, Detail: null);

        public static VerifyOutcome Timeout() => new(Succeeded: false, TimedOut: true, GateFailure: false, Detail: null);

        // The verdict: the package's signature did not verify.
        public static VerifyOutcome Invalid(string detail) => new(Succeeded: false, TimedOut: false, GateFailure: false, Detail: detail);

        // The gate's failure: the tool or its config did not answer.
        public static VerifyOutcome GateFailed(string detail) => new(Succeeded: false, TimedOut: false, GateFailure: true, Detail: detail);
    }
}
