using System.Diagnostics;
using Sy11a.Gate;
using Sy11a.Gate.FileTree;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Test.Cli;

// Runs one test project's built executable directly on MTP (operator decision 1 of
// 2026-10-11), one project at a time. Small projects run inside a bubblewrap
// sandbox (R-071): unshared user and network namespaces, / read-only, a fresh
// tmpfs /tmp, the repository read-only and only the project's results directory
// writable --
// `--die-with-parent` makes the sandboxed test process die with bwrap, so the
// tree kill below still works; because Linux fires PDEATHSIG when the forking
// thread exits, the launcher below starts bwrap on a dedicated parked thread
// (DedicatedThreadProcessStarter), never on the pool. Medium and large run
// unsandboxed, as before. Every tier's test process, medium and large
// included, gets an empty stdin (#1479), never the caller's terminal. The test
// process inherits the host environment minus the interpreter class (#1042; tests need DOCKER_HOST and the
// like; the allowlist is for build processes only) and receives its arguments as
// ArgumentList entries.
internal static class TestProcessRunner
{
    // #1128: the run root of the whole run, handed to every test process, so the packs of one run share one feed.
    internal const string RunDirectoryVariable = "SY11A_TEST_RUN_DIR";

    public static async Task<TestRunResult> RunAsync(TestRunRequest request, CancellationToken cancellationToken)
    {
        if (PrepareResultsDirectory(request) is { } bindFailure)
        {
            return bindFailure;
        }

        TestStartPlan plan = Plan(request);

        // #951, #961: a small-tier run whose bwrap no trusted PATH entry
        // holds is the step's could-not-start answer — never a fall back to
        // the bare name, which would search the gate's own PATH for the
        // sandbox — and a bwrap the ownership check refused is the same
        // answer with the refusal text as the detail. The pattern match
        // binds the file name here, so no constructor below can see a
        // null: a plan that cannot start carries no start info.
        if (plan.FileName is not { } fileName)
        {
            return CouldNotStart(request, plan.Refused ?? "bubblewrap was not found on a trusted PATH entry outside the repository");
        }

        using Process process = new() { StartInfo = CreateStartInfo(plan, fileName) };
        try
        {
            using DedicatedThreadProcessStarter.ProcessStartLease? lease =
                await DedicatedThreadProcessStarter.StartAsync(process).ConfigureAwait(false);
            if (lease is null)
            {
                return CouldNotStart(request, string.Empty);
            }

            // #1479: the child's stdin is a pipe closed right here, so it reads
            // end-of-file, never the caller's terminal; a close that fails has
            // killed the tree and is the could-not-start answer.
            if (ChildProcessStartInfo.CloseStandardInput(process) is { } closeFailure)
            {
                return CouldNotStart(request, closeFailure);
            }

            BuildProcess.OutputCapture capture = new();
            capture.Start(process);
            bool hardKilled = await WaitForExitAsync(process, request.Tier.HardStopDelay, cancellationToken).ConfigureAwait(false);
            string output = await capture.DrainAsync(process, cancellationToken).ConfigureAwait(false);
            return new TestRunResult(process.ExitCode, hardKilled, output);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return CouldNotStart(request, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return CouldNotStart(request, ex.Message);
        }
    }

    // The results directory the sandbox gets as its one writable bind,
    // made safe to hand over: its creation goes through TreeDirectory
    // (#902), the way every directory a run makes below the root is
    // made — the walk for links first, the missing segments one at a
    // time and checked as they are made, the walk again once the
    // directory is there — and it is walked once more right before the
    // run (#794): the tree is untrusted, and a link planted or swapped
    // in since would hand the sandbox — and every file MTP writes — a
    // place outside the repository. An obstruction fails closed: the
    // project is not run, and the refusal comes back as the
    // could-not-start answer — the sentinel exit code maps to SYT-RUN
    // the way every start failure does. Null when the directory stands.
    private static TestRunResult? PrepareResultsDirectory(TestRunRequest request)
    {
        TreeWriteRefusal? createRefusal = TreeDirectory.Create(request.ResultsDirectory, request.RepositoryRoot);
        return createRefusal is null ? null : CouldNotBind(request, createRefusal);
    }

    // Waits for the test process to exit. Returns true when the tool hard-stopped the
    // run: MTP's cooperative --timeout gets the tier limit plus a 60 s grace period
    // (tests that ignore cancellation, e.g. Thread.Sleep, are not stopped by MTP
    // itself), then the process tree is killed. A caller cancellation rethrows.
    private static async Task<bool> WaitForExitAsync(Process process, TimeSpan hardStopDelay, CancellationToken cancellationToken)
    {
        using CancellationTokenSource hardStop = new(hardStopDelay);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, hardStop.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            return false;
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                ProcessHelpers.KillProcessTree(process);
                throw;
            }

            ProcessHelpers.KillProcessTree(process);

            // The tree kill almost always settles the process at once, but a wedged
            // child can outlast it; bound the wait so the gate cannot hang here. On
            // timeout the run is still reported as hard-killed, never thrown out.
            try
            {
                await process.WaitForExitAsync(CancellationToken.None)
                    .WaitAsync(TimeSpan.FromSeconds(30), TimeProvider.System, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }

            return true;
        }
    }

    // The start plan's FileName is the resolved full path of the program
    // that runs (#951): the sandboxed path's bwrap comes from
    // SandboxProgramTrust.Resolve with the request's repository root —
    // the same resolution the preflight probed, #961's ownership check
    // included, against the request's program trust root (the real
    // checkout when the vacuity step runs on its base tree, #1219) — and
    // is null when no trusted PATH entry holds it, with
    // Refused holding the refusal text when the check refused the
    // candidate; the plain path's dotnet is the request's own full path.
    internal static TestStartPlan Plan(TestRunRequest request)
    {
        string targetDirectory = Path.GetDirectoryName(request.TargetPath)!;
        bool sandboxed = request.Tier.Tier is "small";
        List<string> arguments;
        try
        {
            arguments = sandboxed
                ? CreateSandboxedArguments(request, targetDirectory)
                : CreatePlainArguments(request.TargetPath);
        }
        catch (BuildSandboxException ex)
        {
            // #1485: a sandbox the home tmpfs guards refuse (a bind over a
            // closed home folder, a --chdir no bind mounts back) cannot start.
            return new TestStartPlan(FileName: null, Refused: ex.Message, targetDirectory, [], request.RunDirectory);
        }

        AddMtpArguments(arguments, request);
        SandboxProgramResolution startProgram = sandboxed
            ? ResolveSandboxProgram(request)
            : new SandboxProgramResolution(request.DotnetPath, Refused: null);
        return new TestStartPlan(startProgram.Path, startProgram.Refused, targetDirectory, arguments, request.RunDirectory);
    }

    // The sandbox program of a run: the PATH entries of the repository root are skipped, and when the
    // run has a trust root of its own (the vacuity run, #1219) those of BOTH roots are: the real checkout
    // and the base tree the run executes in.
    private static SandboxProgramResolution ResolveSandboxProgram(TestRunRequest request)
    {
        return request.ProgramTrustRoot is { } trustRoot
            ? SandboxProgramTrust.ResolveSkippingBoth(PreflightChecks.BubblewrapExecutable, trustRoot, request.RepositoryRoot)
            : SandboxProgramTrust.Resolve(PreflightChecks.BubblewrapExecutable, request.RepositoryRoot);
    }

    // `fileName` is the start plan's resolved full path (#951), bound
    // non-null by the caller's pattern match — the constructor never sees
    // a null file name.
    //
    // #1042: the interpreter class is stripped from the inherited
    // environment — LD_PRELOAD would load into bwrap on the host before
    // the sandbox exists, and the plain tiers' dotnet host reads
    // DOTNET_STARTUP_HOOKS, the profiler variables and
    // DOTNET_ADDITIONAL_DEPS. Nothing else is touched: the gate sets no
    // environment of its own for the test process (coverage is the
    // --coverlet argument, TMPDIR is bwrap's --setenv inside the sandbox),
    // so the rest (DOCKER_HOST and the like) stays inherited. PATH is
    // deliberately not filtered for any tier: the tests need the
    // host's tools.
    internal static ProcessStartInfo CreateStartInfo(TestStartPlan plan, string fileName)
    {
        ProcessStartInfo startInfo = new(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = plan.WorkingDirectory,
        };
        foreach (string argument in plan.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        GitEnvironment.StripInterpreter(startInfo);
        if (plan.RunDirectory is { } runDirectory)
        {
            startInfo.Environment[RunDirectoryVariable] = runDirectory;
        }

        return startInfo;
    }

    private static List<string> CreatePlainArguments(string targetPath)
    {
        List<string> arguments = [targetPath];
        return arguments;
    }

    // R-071: small tests run under bwrap -- the mandatory sandbox of S-5. The
    // flag list lives in BubblewrapArguments (shared with `mutate`); this
    // method only stages the command that runs inside the sandbox. TMPDIR
    // must be short: MTP opens a Unix domain socket under TMPDIR (or
    // TESTINGPLATFORM_PIPE_DIRECTORY) and the path must stay under 103 bytes, so
    // the writable temp directory is a --tmpfs /tmp inside the sandbox with
    // TMPDIR=/tmp, and a host TESTINGPLATFORM_PIPE_DIRECTORY is unset so it cannot
    // point the pipe at a read-only path. The repository root is bound read-only
    // again after the tmpfs: the repository itself can live under /tmp (CI, test
    // fixtures), where the tmpfs would hide it and the target could not be found.
    // The preflight's --ro-bind / / is needed for the same reason here: without a
    // file system nothing can exec.
    //
    // R-064: coverlet.MTP instruments the test assemblies in the target directory
    // in place, which the read-only repository bind would silently break (empty
    // coverage, exit 0). The --tmp-overlay on top of that bind gives coverlet a
    // writable view of the target directory inside the sandbox; its writes go to
    // an invisible tmpfs and never reach the host. The overlay must come after
    // the read-only repository bind, or the bind would hide it.
    //
    // `Plan` adds the MTP arguments after this method returns, the same way it
    // does for the unsandboxed path: the command stays the dotnet binary and the
    // target assembly, and the sandboxed and plain runs cannot drift on the
    // tail.
    private static List<string> CreateSandboxedArguments(TestRunRequest request, string targetDirectory)
    {
        List<string> command = [request.DotnetPath, request.TargetPath];
        return BubblewrapArguments.Build(
            repositoryRoot: request.RepositoryRoot,
            overlaySource: targetDirectory,
            bindPath: request.ResultsDirectory,
            workingDirectory: targetDirectory,
            extraReadOnlyBinds: [],
            command: command);
    }

    // Built once for both shapes, so the sandboxed and the plain run can never
    // drift apart. R-064: coverage on every run. coverlet.MTP writes its Cobertura
    // file into the project's results directory; nothing reads it yet. The TRX
    // file name comes from the request (the retry writes ".retry.trx"), and each
    // FilterMethods entry adds one --filter-method argument (the flaky retry,
    // R-075); every key is its own ArgumentList entry, nothing goes through a shell.
    // The vacuity run (#1120) adds one --filter-class per class and no coverage.
    private static void AddMtpArguments(IList<string> arguments, TestRunRequest request)
    {
        arguments.Add("--results-directory");
        arguments.Add(request.ResultsDirectory);
        arguments.Add("--report-xunit-trx");
        arguments.Add("--report-xunit-trx-filename");
        arguments.Add(request.TrxFileName);
        if (!request.NoCoverage)
        {
            arguments.Add("--coverlet");
            arguments.Add("--coverlet-output-format");
            arguments.Add("cobertura");
        }

        arguments.Add("--timeout");
        arguments.Add(request.Tier.MtpTimeout);
        foreach (string method in request.FilterMethods)
        {
            arguments.Add("--filter-method");
            arguments.Add(method);
        }

        foreach (string className in request.FilterClasses ?? [])
        {
            arguments.Add("--filter-class");
            arguments.Add(className);
        }
    }

    private static TestRunResult CouldNotStart(TestRunRequest request, string detail)
    {
        // -1 is the tool's could-not-start sentinel: a start failure must map to
        // SYT-RUN, never look like MTP's exit 2 (at least one test failed).
        string message = $"could not start {request.TargetPath} in {Path.GetDirectoryName(request.TargetPath)}";
        return new TestRunResult(-1, HardKilled: false, detail.Length is 0 ? message : $"{message}: {detail}");
    }

    // The refusal of a results directory that cannot be handed to the sandbox:
    // the TreeWriteMessages wording of the obstruction, behind the tool's
    // could-not-start sentinel (-1), so the outcome mapper reports it as SYT-RUN.
    private static TestRunResult CouldNotBind(TestRunRequest request, TreeWriteRefusal refusal)
    {
        return new TestRunResult(
            -1,
            HardKilled: false,
            $"could not bind the results directory of {request.ProjectName} into the sandbox: {refusal.Message}");
    }
}
