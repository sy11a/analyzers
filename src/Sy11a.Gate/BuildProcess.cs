using System.ComponentModel;
using System.Diagnostics;

namespace Sy11a.Gate;

// The shared runner for the tools' child `dotnet build` invocations (plan 0001 M7,
// "The shared runner"), modelled on the lint's BuildRunner and the test tool's
// TestBuildRunner: arguments go in one ArgumentList entry each (no quoting or
// joining, so a value can never be split or turned into extra switches), the child
// environment is the GateEnvironment allowlist, node reuse is off in both forms, the
// working directory is caller-supplied (the repository's nuget.config / global.json
// must be visible), extra environment variables are caller-supplied (the lint passes
// MSBUILDLOGTASKINPUTS=1 for the build logger's task inputs), the output is returned
// as one string (for its tail; bounded, BoundedOutputText), and cancellation kills the whole process tree.
//
// When the caller passes a non-null `BuildSandbox`, the child is `bwrap`,
// started by the resolved full path the sandbox value carries (#951) - or,
// for a restore with a network of its own (BuildSandbox.OwnNetwork, #1438
// part b), `setpriv` by its resolved full path, with the unshare anchor,
// pasta and then bwrap as its command (BuildSandboxArguments.Command); the
// dotnet invocation runs inside the sandbox, with the same argument list and
// the same environment rules as the unsandboxed path (decision 0009). Building the
// sandbox can fail (today: a read-only path the caller listed does not exist on the
// host); in that case `BuildSandboxArguments.Build` throws `BuildSandboxException`
// from this `RunAsync`, outside the "failures come back in the result" contract
// below. The exception is kept thrown, not swallowed, and the lint is expected to
// map it to the SY-SANDBOX exit-2 condition.
//
// The full-path rule (#972, and the #1094 review's minor 1): every program this
// runner starts runs by its FULL path - the dotnet of the direct child, the
// dotnet bwrap execs inside the sandbox, and the bwrap itself. A path that is
// not fully qualified is answered BEFORE any start info is built: the
// could-not-start result (exit 2, the rule named in the message). The shared
// factory refuses such a path too, but it refuses it by throwing - and that
// throw happens while the start info is built, outside the try blocks below,
// so it would escape this runner's "failures come back in the result"
// contract. The refusal is answered here instead, so a relative program is a
// fail-closed exit 2 and never a crash.
public static class BuildProcess
{
    // Per M4 review 3 finding 5: MSBUILDDISABLENODEREUSE=1 is the env-var form of
    // -nodeReuse:false so a build-server child cannot re-enable reuse. The const is
    // the variable NAME only; the value is set as a literal below.
    private const string DisableNodeReuseEnv = "MSBUILDDISABLENODEREUSE";

    // #429: the logger's process builds no project, so no repository task runs next
    // to the logger; decision 0009 residual "in-process tampering with the logger".
    private const string NoInProcNodeEnv = "MSBUILDNOINPROCNODE";

    // pasta's own line when it cannot start its command (#1438, measured
    // on pasta 0^20260120; see IsSandboxProgramLine).
    private const string PastaCommandStartFailure = "Failed to start command or shell";

    // A child that exits but leaves a grandchild holding the pipes can only delay the
    // drain, never hang the gate (same bound as the test tool's output capture).
    private static readonly TimeSpan _drainTimeout = TimeSpan.FromSeconds(10);

    // The one runner (decision 0009). `BuildSandbox?` selects the path:
    // null runs the build directly (today's behaviour, the unsandboxed path
    // below); non-null runs it under bwrap with the trusted roots
    // read-only. The bwrap to start is the sandbox value's resolved full path
    // (#951) — the one path the sandbox decision resolved before any
    // repository code ran and handed to the probe, the restore and this
    // build; BuildProcess never resolves a program itself, and no overload
    // resolves a program by name, so neither takes a repository root.
    // CancellationToken stays the last parameter to satisfy
    // CA1068, which is enforced by the gate's own analyzer policy and may
    // not be suppressed through [SuppressMessage], #pragma warning disable,
    // or the globalconfig.
    public static async Task<BuildProcessResult> RunAsync(
        string dotnetPath,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IEnumerable<KeyValuePair<string, string>>? environment,
        BuildSandbox? sandbox,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dotnetPath);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);

        if (sandbox is null)
        {
            return await RunUnsandboxedAsync(
                dotnetPath,
                arguments,
                workingDirectory,
                environment,
                ProcessStartRetry.SystemStart,
                TimeProvider.System,
                cancellationToken).ConfigureAwait(false);
        }

        return await RunSandboxedAsync(dotnetPath, arguments, workingDirectory, environment, sandbox, cancellationToken).ConfigureAwait(false);
    }

    // Detects a sandboxed run whose exit is nonzero and whose first non-blank
    // output line is bwrap's own `bwrap: ` line: bwrap writes that line to
    // stderr (the captured output holds both streams) when its setup failed
    // before the command ran - a sandbox failure, not a restore/build failure;
    // callers map the BuildSandboxException to SY-SANDBOX without a retry (#541).
    // The restore, the build and the lint's graph read (#1369) share it.
    //
    // Known limit (#590, kept on purpose): the label rests on the output text
    // alone. Repository code that runs during restore/build can itself print a
    // first line starting with `bwrap: ` and then fail, and that run is labelled
    // SY-SANDBOX instead of SY-BUILD. No reliable signal separates the two
    // today: bwrap exits 1 on its own setup failures, which is also the exit
    // code a failed dotnet build/restore returns, and the sandbox argv carries
    // no start marker (bwrap's --json-status-fd would, but it needs an extra
    // inherited descriptor, a change to the sandbox contract, not a label).
    // The misreading is fail-closed: the run still ends in exit 2 with no
    // retry and no pass; it only names the wrong cause. The reverse (a real
    // setup failure labelled SY-BUILD and retried) cannot happen, because the
    // check reads the first non-blank line, where bwrap writes before any
    // child output exists. Runtime failures after bwrap printed its line, such
    // as `bwrap: Creating new namespace failed` or `open /proc/N/ns/ns failed`,
    // are covered the same way.
    public static void ThrowIfSandboxDidNotStart(BuildSandbox? sandbox, BuildProcessResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (sandbox is null || result.ExitCode is 0)
        {
            return;
        }

        foreach (string rawLine in result.Output.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (IsSandboxProgramLine(sandbox, line))
            {
                throw new BuildSandboxException("the build sandbox did not start: " + line);
            }

            return;
        }
    }

    // The first line of a sandbox program's own failure: bwrap's always;
    // for a restore with a network of its own (#1438 part b) the chain's
    // in front of bwrap too - it fails before bwrap or anything under it
    // ran, and that is the sandbox that did not start (SY-SANDBOX, no
    // retry), never a failed restore. The chain's lines are a fixed list,
    // measured on pasta 0^20260120 and util-linux 2.41.3 (Fedora 43,
    // #1438):
    // - pasta's option errors carry the program path as invoked, not
    //   "pasta:" ("/usr/bin/pasta: unrecognized option '--bogus'");
    // - pasta that cannot start its command prints "Failed to start
    //   command or shell: <reason>" (exit 1);
    // - setpriv that cannot exec unshare prints "setpriv: failed to
    //   execute <path>: <reason>" (exit 127);
    // - unshare that cannot make the anchor's namespaces or exec the next
    //   program prints "unshare: <reason>" ("unshare: failed to execute
    //   <path>: <reason>", exit 127).
    // A quiet pasta that ran prints nothing. The #590 limit above holds
    // for these lines the same way. Known limit (the PR #1471 review's
    // m2, kept): pasta's own fatal setup messages carry no prefix at all
    // ("Failed to join network namespace: <reason>", "Couldn't ..."), and
    // a list of them would be a guess, so such a failure reads as a failed
    // restore - retried, then SY-BUILD: fail closed, the wrong cause named.
    // The robust signal would be bwrap's --json-status-fd (a line only a
    // started bwrap writes), but on a descriptor of its own it needs an
    // extra inherited descriptor, and on the output pipes it mixes bwrap's
    // JSON into the bounded output the callers read and show.
    private static bool IsSandboxProgramLine(BuildSandbox sandbox, string line)
    {
        if (line.StartsWith("bwrap: ", StringComparison.Ordinal))
        {
            return true;
        }

        return sandbox.OwnNetwork is { } network
            && (line.StartsWith(network.PastaPath + ": ", StringComparison.Ordinal)
                || line.StartsWith(PastaCommandStartFailure, StringComparison.Ordinal)
                || line.StartsWith("setpriv: ", StringComparison.Ordinal)
                || line.StartsWith("unshare: ", StringComparison.Ordinal));
    }

    // Today's path: the dotnet build child runs directly, on the host file
    // system, with the gate's allowlisted environment and the appended
    // -nodeReuse:false. Kept verbatim for the null-sandbox case.
    // The start and the delay between start attempts are seams for the ETXTBSY rows.
    internal static async Task<BuildProcessResult> RunUnsandboxedAsync(
        string dotnetPath,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IEnumerable<KeyValuePair<string, string>>? environment,
        Func<Process, bool> start,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        string commandLine = $"dotnet {string.Join(' ', arguments)}";

        // #1094 (the #972 review's minor 1): the child runs by its full path
        // or not at all. A bare name (or a relative one) would have the
        // kernel search this process's own, unfiltered PATH, whose empty,
        // relative or in-repository entries run a program of the code under
        // check. The shared factory refuses such a path, but it refuses it
        // by THROWING, and that throw would escape this runner's failure
        // contract (the throw happens while the start info is built, before
        // the try below). The answer is the could-not-start result - exit 2,
        // the rule named - never a crash.
        if (!Path.IsPathFullyQualified(dotnetPath))
        {
            return CouldNotStart(commandLine, workingDirectory, NotFullyQualified("build program", dotnetPath));
        }

        ProcessStartInfo startInfo = CreateStartInfo(dotnetPath, arguments, workingDirectory, environment);

        Process? process = null;
        try
        {
            process = await ProcessStartRetry.StartAsync(startInfo, start, timeProvider, cancellationToken).ConfigureAwait(false);
            if (process is null)
            {
                return CouldNotStart(commandLine, workingDirectory, string.Empty);
            }

            return await WaitAndDrainAsync(process, cancellationToken).ConfigureAwait(false);
        }
        catch (Win32Exception ex)
        {
            return CouldNotStart(commandLine, workingDirectory, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return CouldNotStart(commandLine, workingDirectory, ex.Message);
        }
        finally
        {
            process?.Dispose();
        }
    }

    // The sandboxed build path (decision 0009). The child is bwrap, started
    // by the full path the sandbox value carries (#951): the sandbox
    // decision resolved it ONCE with the run's repository root — the root of
    // the code under check, not the build's working directory (that can be a
    // run directory outside the checkout, and a PATH entry of the checkout
    // must never supply a bwrap of its own, which would BE the sandbox) —
    // BEFORE any repository code ran, and passed that one path to the probe,
    // the restore and this build, so the probe and the run start one
    // program. BuildProcess never resolves a program itself; a bwrap file
    // that vanished since the decision is the could-not-start answer below,
    // never a fall back to the bare name. Trusted means outside the
    // repository and the current directory; since #961 the one resolution
    // also passes SandboxProgramTrust's ownership check (the program and
    // every directory of both its chains root-owned, no group/world-write
    // bit), so a plant in a user-writable PATH directory across runs is
    // refused before this runner can start it. The restore executes
    // repository code that could plant a bwrap in what it can write outside
    // the repository (its $HOME is read-only since #962, but the
    // resolve-once rule does not depend on that).
    // A restore with a network of its own (#1438 part b) starts setpriv
    // instead, by the full path the decision resolved and trusted like
    // bwrap's, with the unshare anchor, pasta and bwrap as its command
    // (BuildSandboxArguments.Command): setpriv's --pdeathsig binds the
    // anchor to the starting thread the way --die-with-parent binds bwrap,
    // and the anchor's PID namespace takes pasta, bwrap and the restore
    // down with it (pasta itself clears a parent-death signal, the PR
    // #1471 review's M1), so the dedicated starter below serves the chain
    // unchanged.
    // bwrap's command, after `--`, is the dotnet invocation today's path
    // produces (the same argument list, with -nodeReuse:false appended when
    // the caller has not already passed it). The environment rules and the
    // MSBUILDDISABLENODEREUSE=1 and MSBUILDNOINPROCNODE=1 settings apply to
    // bwrap: bwrap inherits and forwards the environment, and a tracked
    // build file that targets the build process still cannot re-enable node
    // reuse or run a project in the logger's process. bwrap itself is
    // started through DedicatedThreadProcessStarter because --die-with-parent
    // binds to the forking thread; the lease spans the process's whole life
    // and is disposed only after the output has been drained.
    //
    // ETXTBSY inside the sandbox (#1222): bwrap starts, but its own execvp of
    // a dotnet that a forked child still holds open for writing fails, and
    // that comes back as bwrap's exit 1 with the one line
    // "bwrap: execvp <dotnet>: Text file busy" - never as a start that threw,
    // so ProcessStartRetry cannot see it. Nothing ran inside the sandbox yet,
    // so the run is retried on the same bound and schedule as
    // ProcessStartRetry (at most 5 attempts, 10/20/40/80 ms), each attempt
    // with a fresh Process and a fresh starter lease; a cancellation during a
    // pause stops the retries. Only that exact answer is retried: any other
    // output - a dotnet that ran and printed the same words among others
    // included - is the result as it came.
    private static async Task<BuildProcessResult> RunSandboxedAsync(
        string dotnetPath,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IEnumerable<KeyValuePair<string, string>>? environment,
        BuildSandbox sandbox,
        CancellationToken cancellationToken)
    {
        string commandLine = $"bwrap (sandboxed dotnet {string.Join(' ', arguments)})";

        // Both programs of this path - the sandbox program and the dotnet it
        // execs inside the sandbox - run by their full path or not at all.
        // The refusals are answered before any start info is built (exit 2,
        // the rule named), never by a throw out of the run.
        BuildProcessResult? refusal = RefuseUnqualifiedPrograms(
            dotnetPath,
            sandbox,
            commandLine,
            workingDirectory);
        if (refusal is not null)
        {
            return refusal;
        }

        // #1417: the run tree's roots still name the directories the plan
        // pinned - before this sandbox binds them, after the refusals above
        // (their order unchanged) and before the argument builder reads the
        // file system (a moved root gets the pin's message, not the
        // builder's), and again once it ended, before the caller reads
        // anything the sandbox could have planted (the closure check, the
        // retry's reset, the next plan's binds). A refusal is the
        // BuildSandboxException every caller reports as SY-SANDBOX.
        SandboxRootPin.RequireUnchanged(sandbox.PinnedRoots, SandboxRootPin.BeforeStart);
        IReadOnlyList<string> dotnetArguments = AppendDisableNodeReuse(arguments);
        IReadOnlyList<string> bwrapArguments = BuildSandboxArguments.Build(sandbox, workingDirectory, dotnetPath, dotnetArguments);
        (string program, IReadOnlyList<string> programArguments) = BuildSandboxArguments.Command(sandbox, bwrapArguments);
        ProcessStartInfo startInfo = CreateSandboxStartInfo(program, dotnetPath, programArguments, workingDirectory, environment);
        BuildProcessResult result = await RunSandboxedWithBusyRetryAsync(startInfo, commandLine, workingDirectory, dotnetPath, cancellationToken).ConfigureAwait(false);
        SandboxRootPin.RequireUnchanged(sandbox.PinnedRoots, SandboxRootPin.AfterExit);
        return result;
    }

    // The ETXTBSY retry of the sandboxed run (#1222, see RunSandboxedAsync).
    private static async Task<BuildProcessResult> RunSandboxedWithBusyRetryAsync(
        ProcessStartInfo startInfo,
        string commandLine,
        string workingDirectory,
        string dotnetPath,
        CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            BuildProcessResult result = await RunSandboxedOnceAsync(startInfo, commandLine, workingDirectory, cancellationToken).ConfigureAwait(false);
            if (attempt >= ProcessStartRetry.MaxStartAttempts || !IsSandboxedExecBusy(result, dotnetPath))
            {
                return result;
            }

            await Task.Delay(ProcessStartRetry.RetryDelay(attempt), TimeProvider.System, cancellationToken).ConfigureAwait(false);
        }
    }

    // One attempt of the sandboxed run: a fresh Process, started through its
    // own DedicatedThreadProcessStarter lease, waited and drained; the lease
    // is disposed only after the output has been drained.
    private static async Task<BuildProcessResult> RunSandboxedOnceAsync(
        ProcessStartInfo startInfo,
        string commandLine,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        using Process process = new() { StartInfo = startInfo };
        DedicatedThreadProcessStarter.ProcessStartLease? lease = null;
        try
        {
            lease = await DedicatedThreadProcessStarter.StartAsync(process).ConfigureAwait(false);
            if (lease is null)
            {
                return CouldNotStart(commandLine, workingDirectory, string.Empty);
            }

            return await WaitAndDrainAsync(process, cancellationToken).ConfigureAwait(false);
        }
        catch (Win32Exception ex)
        {
            return CouldNotStart(commandLine, workingDirectory, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return CouldNotStart(commandLine, workingDirectory, ex.Message);
        }
        finally
        {
            lease?.Dispose();
        }
    }

    // bwrap's own answer to an ETXTBSY of its execvp: exit 1 and that one line
    // alone, naming the dotnet it was to exec. Off Windows only, like the
    // errno filter of ProcessStartRetry (the sandbox is Linux only anyway).
    private static bool IsSandboxedExecBusy(BuildProcessResult result, string dotnetPath)
    {
        string busy = $"bwrap: execvp {dotnetPath}: Text file busy";
        return !OperatingSystem.IsWindows()
            && result.ExitCode is 1
            && string.Equals(result.Output.Trim(), busy, StringComparison.Ordinal);
    }

    // The full-path refusals of the sandboxed path (#972's rule, the #1094
    // review's minor 1), in one place and on the one refusal wording below
    // (NotFullyQualified, the same wording the direct child gets), so the
    // answers cannot drift:
    //
    // - The SANDBOX PROGRAM runs by its full path or not at all. The
    //   BuildSandbox value carries the resolved full path of bwrap (#951); a
    //   value that is not fully qualified - a future caller passing "bwrap" -
    //   would have the kernel search this process's own, unfiltered PATH for
    //   it, and an entry under the checkout would then BE the sandbox (the
    //   program whose binds are the security boundary). The answer is the
    //   could-not-start result (exit 2, the message says why), never a
    //   bare-name start; the probe answers the same rule with "no sandbox
    //   available".
    //
    // - The INNER DOTNET - the command bwrap execs inside the sandbox - runs
    //   by its full path too: bwrap execs it against the child's PATH, so a
    //   bare name (or a relative one) would be resolved by a PATH search
    //   there, and the gate's own allowlisted PATH is built around this very
    //   dotnet path. Nothing checked the inner program before; the answer is
    //   the same could-not-start result, never a throw out of the run.
    //
    // Null when both programs may start.
    private static BuildProcessResult? RefuseUnqualifiedPrograms(
        string dotnetPath,
        BuildSandbox sandbox,
        string commandLine,
        string workingDirectory)
    {
        return UnqualifiedProgramRefusal(dotnetPath, sandbox) is { } detail
            ? CouldNotStart(commandLine, workingDirectory, detail)
            : null;
    }

    // The refusal's reason alone (null when both programs may start), for a
    // caller that answers it in its own shape: the lint's graph read
    // (#1369) turns it into a sandbox failure (SY-SANDBOX, no retry)
    // instead of reading the could-not-start exit as a failed graph read.
    public static string? UnqualifiedProgramRefusal(string dotnetPath, BuildSandbox sandbox)
    {
        ArgumentNullException.ThrowIfNull(dotnetPath);
        ArgumentNullException.ThrowIfNull(sandbox);
        if (!Path.IsPathFullyQualified(sandbox.BubblewrapPath))
        {
            return NotFullyQualified("sandbox program", sandbox.BubblewrapPath);
        }

        if (NetworkProgramRefusal(sandbox.OwnNetwork) is { } network)
        {
            return network;
        }

        return Path.IsPathFullyQualified(dotnetPath) ? null : NotFullyQualified("sandboxed dotnet program", dotnetPath);
    }

    // #1438 part b: the programs in front of bwrap in a restore with a
    // network of its own run by their full paths too - setpriv is the
    // program the runner starts, and unshare and pasta are the ones the
    // chain execs (a bare name there would be searched on the child's
    // PATH). Null when the sandbox names no network of its own or every
    // path is full.
    private static string? NetworkProgramRefusal(RestoreNetwork? network)
    {
        if (network is null)
        {
            return null;
        }

        if (!Path.IsPathFullyQualified(network.SetprivPath))
        {
            return NotFullyQualified("sandbox network program (setpriv)", network.SetprivPath);
        }

        if (!Path.IsPathFullyQualified(network.UnsharePath))
        {
            return NotFullyQualified("sandbox network program (unshare)", network.UnsharePath);
        }

        return Path.IsPathFullyQualified(network.PastaPath)
            ? null
            : NotFullyQualified("sandbox network program (pasta)", network.PastaPath);
    }

    // Closes the child's stdin, awaits exit, drains stdout/stderr, and
    // returns the result. Shared by the unsandboxed and sandboxed paths so
    // the stdin close, the wait/drain behaviour and the cancellation
    // handling stay identical.
    //
    // #1481: the start info redirects stdin (ChildProcessStartInfo.Create),
    // and the pipe is closed here, right after the start and before any
    // wait: the restore, the build and the graph read - repository MSBuild
    // code, inside bwrap or not - read end-of-file from fd 0, never the
    // terminal sy11a-lint runs from, and never hang on an open pipe. A
    // close that fails has killed the tree and throws
    // InvalidOperationException with the reason; both start paths catch it
    // and answer could-not-start (exit 2, the reason as the detail), never
    // a success - and the sandboxed path's ETXTBSY retry does not match it.
    private static async Task<BuildProcessResult> WaitAndDrainAsync(
        Process process,
        CancellationToken cancellationToken)
    {
        if (ChildProcessStartInfo.CloseStandardInput(process) is { } closeFailure)
        {
            throw new InvalidOperationException(closeFailure);
        }

        OutputCapture capture = new();
        capture.Start(process);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillProcessTree(process);
            throw;
        }

        string output = await capture.DrainAsync(process, cancellationToken).ConfigureAwait(false);
        return new BuildProcessResult(process.ExitCode, output);
    }

    private static IReadOnlyList<string> AppendDisableNodeReuse(IReadOnlyList<string> arguments)
    {
        if (HasNodeReuseSwitch(arguments))
        {
            return arguments;
        }

        return [.. arguments, "-nodeReuse:false"];
    }

    // The sandboxed start info: the bwrap full path the sandbox value
    // carries (#951) - or setpriv's, for a restore with a network of its
    // own (#1438 part b) - never the bare name and never a fresh lookup — the
    // sandbox is not a program a checkout's PATH entry may supply, and the
    // one path the decision resolved is the one path that runs. Everything
    // else is the unsandboxed path's own shape.
    private static ProcessStartInfo CreateSandboxStartInfo(
        string sandboxProgram,
        string dotnetPath,
        IReadOnlyList<string> sandboxArguments,
        string workingDirectory,
        IEnumerable<KeyValuePair<string, string>>? environment)
    {
        ProcessStartInfo startInfo = ChildProcessStartInfo.Create(
            sandboxProgram,
            sandboxArguments,
            workingDirectory);

        ApplyBuildEnvironment(startInfo, dotnetPath, environment);
        return startInfo;
    }

    private static ProcessStartInfo CreateStartInfo(
        string dotnetPath,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IEnumerable<KeyValuePair<string, string>>? environment)
    {
        ProcessStartInfo startInfo = ChildProcessStartInfo.Create(dotnetPath, arguments, workingDirectory);

        // Per M7 (track B): the gate appends `-nodeReuse:false` itself, but only when the
        // caller has not already passed a node-reuse switch (in any of `dotnet`'s four
        // accepted forms: `-nodeReuse:`, `-nr:`, `/nodeReuse:`, `/nr:`). The check is
        // case-insensitive. The arguments the caller passed stay unchanged and in order
        // (track B relies on that); the gate adds at most one new entry, at the tail.
        if (!HasNodeReuseSwitch(arguments))
        {
            startInfo.ArgumentList.Add("-nodeReuse:false");
        }

        ApplyBuildEnvironment(startInfo, dotnetPath, environment);
        return startInfo;
    }

    // Shared environment rule for both the unsandboxed and sandboxed paths:
    // the allowlisted host environment (PATH rebuilt around the supplied
    // dotnet path, so the build inside the sandbox sees the same PATH the
    // unsandboxed build gets), then the caller's extra variables, then
    // MSBUILDDISABLENODEREUSE=1 and MSBUILDNOINPROCNODE=1 last so a caller
    // cannot re-enable node reuse or run a project in the logger's process.
    // Only the executable name and the argument list differ between the two
    // paths; the environment stays identical.
    private static void ApplyBuildEnvironment(
        ProcessStartInfo startInfo,
        string dotnetPath,
        IEnumerable<KeyValuePair<string, string>>? environment)
    {
        GateEnvironment.ApplyAllowlist(startInfo, dotnetPath);
        if (environment is not null)
        {
            foreach ((string name, string value) in environment)
            {
                startInfo.Environment[name] = value;
            }
        }

        startInfo.Environment[DisableNodeReuseEnv] = "1";
        startInfo.Environment[NoInProcNodeEnv] = "1";
    }

    private static bool HasNodeReuseSwitch(IReadOnlyList<string> arguments)
    {
        foreach (string argument in arguments)
        {
            if (argument.StartsWith("-nodeReuse:", StringComparison.OrdinalIgnoreCase)
                || argument.StartsWith("-nr:", StringComparison.OrdinalIgnoreCase)
                || argument.StartsWith("/nodeReuse:", StringComparison.OrdinalIgnoreCase)
                || argument.StartsWith("/nr:", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // Shared with Sy11a.Lint's BumpCommand via the InternalsVisibleTo grant.
    internal static BuildProcessResult CouldNotStart(string commandLine, string workingDirectory, string detail)
    {
        string message = $"could not start {commandLine} in {workingDirectory}";
        return new BuildProcessResult(2, detail.Length is 0 ? message : $"{message}: {detail}");
    }

    // The one wording of the full-path refusal (#972's rule, the #1094 review's
    // minor 1): the program that could not be started is named, and the rule
    // is named with it, so an operator who reads the message alone sees WHY
    // the run did not start. The same wording serves the direct child, the
    // sandbox program, and the inner dotnet of the sandbox, so no two of the
    // answers can drift apart.
    private static string NotFullyQualified(string subject, string path)
        => $"the {subject} is not a fully qualified path, never a bare name the PATH would search (#972): {path}";

    // Shared with Sy11a.Lint's BumpCommand via the InternalsVisibleTo grant.
    internal static void KillProcessTree(Process process)
    {
        try { if (!process.HasExited) { process.Kill(entireProcessTree: true); } }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    // Captures stdout and stderr into one buffer. The reads run in the background and
    // append as chunks arrive, so the text captured so far is always available. The
    // buffer is bounded (BoundedOutputText: the head and the tail are kept), so a
    // child that writes without end cannot grow the gate's memory without end.
    // Shared with HostPackagesRoot's nuget-locals probe (#1369 S3-0), Sy11a.Arch's jscpd run
    // and Sy11a.Test's test, Stryker and installer runs (one copy, SYA1201).
    public sealed class OutputCapture
    {
        private readonly BoundedOutputText _text = new();
        private readonly Lock _lock = new();
        private readonly List<Task> _reads = [];

        public void Start(Process process)
        {
            _reads.Add(ReadAsync(process.StandardOutput));
            _reads.Add(ReadAsync(process.StandardError));
        }

        // Waits for both readers to reach the end of their streams, at most the drain
        // timeout. On expiry the process tree is killed (a no-op when it has exited
        // already) and the output captured so far is returned.
        public async Task<string> DrainAsync(Process process, CancellationToken cancellationToken)
        {
            try
            {
                await Task.WhenAll(_reads).WaitAsync(_drainTimeout, TimeProvider.System, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                KillProcessTree(process);
            }

            return Snapshot();
        }

        private async Task ReadAsync(StreamReader reader)
        {
            char[] buffer = new char[4096];
            try
            {
                int read;
                while ((read = await reader.ReadAsync(buffer, CancellationToken.None).ConfigureAwait(false)) > 0)
                {
                    Append(new string(buffer, 0, read));
                }
            }
            catch (ObjectDisposedException) { }
            catch (IOException) { }
        }

        private void Append(string text)
        {
            lock (_lock)
            {
                _text.Append(text);
            }
        }

        private string Snapshot()
        {
            lock (_lock)
            {
                return _text.ToString();
            }
        }
    }
}