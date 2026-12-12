using System.Globalization;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Arch.Cli;

// The start of the load child (#1369 S2b, plan section 3): the trusted
// dotnet by its full path runs this tool's own assembly - resolved from the
// assembly's location, so a test's output directory and the packed tool
// (PackAsTool: the runtimeconfig.json and deps.json lie beside the dll)
// both work, never through the apphost and never by a PATH lookup - with
// the hidden `__load` subcommand, through BuildProcess (the GateEnvironment
// allowlist, node reuse off, the output tail captured). On Linux it runs
// under ToolLoadSandbox's plan with the load's one bwrap: the real $HOME,
// the trusted dotnet, the run's packages folder, the host's packages root
// and the tool directory read-only, the repository and the run directory writable, the PID
// namespace and --die-with-parent; the child is started from the tool
// directory's REAL path, the one bound read-only. Off Linux (ruling Q1) the
// same child runs unsandboxed and says so on stderr.
//
// The plan is ToolLoadRun's (#1369 S4-2a). The child's environment adds
// DOTNET_HOST_PATH (the trusted dotnet: MSBuildLocator and the BuildHost's
// tool tasks read it) and ToolLoadRun.PackagesEnvironment's NUGET_PACKAGES
// (the run's packages folder the restores wrote) and NUGET_FALLBACK_PACKAGES
// (the host's packages root, #1369 S3), the restore's own two, so the
// design-time build resolves what the restore resolved. A plan
// that cannot be built and a bwrap that did not start are SY-SANDBOX, and so
// is a child past the load's deadline (LoadDeadline), whose process tree is
// killed.
internal static class LoadChildProcess
{
    // The stderr line of a load the sandbox does not cover (next to the
    // restore's RestoreRunner.UnsandboxedPlatformLine).
    internal const string UnsandboxedPlatformLine = "sy11a-arch: the workspace load runs unsandboxed: the build sandbox does not support this platform (decision 0009, #1369)";

    // The refusals of a load ToolLoadRun cannot start (#1369 review minor 5,
    // S2b): Linux with no bwrap, and a sandboxed load with no packages of
    // its run.
    private const string NoBubblewrapRefusal = "the load on Linux has no bwrap, and the workspace load never runs unsandboxed on Linux";

    private const string NoPackagesRefusal = "the sandboxed load has no packages folder of its run";

    private const string DotnetHostPathVariable = "DOTNET_HOST_PATH";

    // The child's own phase lines (load.child.workspace, load.child.generators)
    // are echoed when the switch is on; nothing else of its output is.
    private const string ChildPhasePrefix = "phase: " + LoadPhases.Child + ".";

    // The longest a phase line can be; a longer line is not one.
    private const int MaxPhaseLineChars = 80;

    // The load's deadline (#1369 review minor 1), on the pattern of the lint's
    // bounded children (a linked token with CancelAfter, the process tree
    // killed on expiry): a child that neither answers nor exits fails the
    // load as SY-SANDBOX instead of holding the gate. Generous on purpose:
    // the design-time build of a large solution takes minutes.
    internal static readonly TimeSpan LoadDeadline = TimeSpan.FromMinutes(30);

    // The test seam of the tool assembly the child runs (PR #1427): an
    // in-process test host's own Sy11a.Arch.dll is the one coverage
    // instruments in place, and its exit hook fails in the sandbox; a test
    // starts the plain tool copy instead. Flow-local (AsyncLocal), so it
    // reaches only the runs of the scope's own flow, and reachable only
    // through InternalsVisibleTo - never an environment variable or an
    // option, since it decides what runs inside the sandbox. Null - this
    // assembly's own location - everywhere else, production included.
    private static readonly AsyncLocal<ToolAssemblyScope?> _toolAssembly = new();

    public static async Task<Ran> RunAsync(LoadChildInvocation invocation, string runDirectory, string requestPath, CancellationToken cancellationToken)
    {
        string dotnetPath = DotnetHost.Resolve();
        string toolAssembly = _toolAssembly.Value?.Path ?? typeof(LoadChildProtocol).Assembly.Location;
        if (string.IsNullOrEmpty(toolAssembly) || Path.GetDirectoryName(toolAssembly) is not { Length: > 0 } toolDirectory)
        {
            return new Ran(Result: null, SandboxFailure("the tool's own assembly has no location on disk, so the load child cannot be started"));
        }

        TimeSpan deadline = invocation.Deadline ?? LoadDeadline;
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            ToolLoadStart start = await ToolLoadRun.PlanAsync(LoadRequest(invocation, dotnetPath, toolDirectory), runDirectory, cancellationToken).ConfigureAwait(false);
            string[] arguments = [Path.Combine(start.ToolDirectory, Path.GetFileName(toolAssembly)), LoadChildProtocol.Subcommand, LoadChildProtocol.RequestOption, requestPath];
            timeout.CancelAfter(deadline);
            BuildProcessResult result = await PhaseTiming.TimeAsync(
                LoadPhases.Child,
                async () => await BuildProcess.RunAsync(dotnetPath, arguments, start.WorkingDirectory, ChildEnvironment(dotnetPath, invocation.Packages), start.Sandbox, timeout.Token).ConfigureAwait(false)).ConfigureAwait(false);
            BuildProcess.ThrowIfSandboxDidNotStart(start.Sandbox, result);
            await EchoChildPhasesAsync(result.Output).ConfigureAwait(false);
            return new Ran(result, Failure: null);
        }
        catch (BuildSandboxException ex)
        {
            return new Ran(Result: null, SandboxFailure(ex.Message));
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // BuildProcess killed the child's process tree when the wait was
            // cancelled; nothing of the child's answer is read.
            return new Ran(Result: null, SandboxFailure($"the load child timed out after {DeadlineText(deadline)}; its process tree was killed"));
        }
    }

    // Starts the load child from `toolAssemblyPath` (a full path to a
    // Sy11a.Arch.dll with its runtimeconfig.json and deps.json beside it)
    // for the runs of this flow until the scope is disposed; the tool
    // directory bound read-only follows it. The nearest enclosing scope
    // still open comes back on dispose.
    internal static IDisposable UseToolAssembly(string toolAssemblyPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(toolAssemblyPath);
        ToolAssemblyScope scope = new(Path.GetFullPath(toolAssemblyPath), _toolAssembly.Value);
        _toolAssembly.Value = scope;
        return scope;
    }

    // The load's start (#1369 S4-2a): ToolLoadRun plans it, on Linux in
    // ToolLoadSandbox's plan whose tool directory is the real path bound
    // read-only, with the repository the plan binds as the working directory;
    // elsewhere (ruling Q1) unsandboxed in the caller's cwd, said on stderr.
    private static ToolLoadRequest LoadRequest(LoadChildInvocation invocation, string dotnetPath, string toolDirectory)
    {
        return new ToolLoadRequest(
            dotnetPath,
            invocation.RepositoryRoot,
            invocation.WorkingDirectory,
            toolDirectory,
            invocation.Workspace,
            UnsandboxedPlatformLine,
            NoBubblewrapRefusal,
            NoPackagesRefusal,
            ToolLoadSandbox.SandboxSubject,
            invocation.BubblewrapPath,
            invocation.Packages);
    }

    private static string DeadlineText(TimeSpan deadline)
    {
        return deadline.TotalMinutes >= 1
            ? $"{deadline.TotalMinutes.ToString("0.#", CultureInfo.InvariantCulture)} minutes"
            : $"{deadline.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture)} seconds";
    }

    internal static LoadOutcome.Failed SandboxFailure(string message) =>
        new($"the load sandbox cannot run the workspace load: {message}", LoadOutcome.SandboxRuleId);

    private static List<KeyValuePair<string, string>> ChildEnvironment(string dotnetPath, ToolPackages? packages)
    {
        List<KeyValuePair<string, string>> environment = [new(DotnetHostPathVariable, dotnetPath), .. ToolLoadRun.PackagesEnvironment(packages)];

        if (string.Equals(Environment.GetEnvironmentVariable(PhaseTiming.SwitchVariable), "1", StringComparison.Ordinal))
        {
            environment.Add(new(PhaseTiming.SwitchVariable, "1"));
        }

        return environment;
    }

    // Report only (#1368 C8): a line of the child's output that has exactly
    // the shape of a child phase line - the prefix, a lower-case name, the
    // seconds - goes to stderr when the switch is on. Nothing else of the
    // output is read; the result file is the child's only answer.
    private static async Task EchoChildPhasesAsync(string output)
    {
        if (!string.Equals(Environment.GetEnvironmentVariable(PhaseTiming.SwitchVariable), "1", StringComparison.Ordinal))
        {
            return;
        }

        foreach (string line in PhaseLines(output))
        {
            await Console.Error.WriteLineAsync(line.AsMemory(), CancellationToken.None).ConfigureAwait(false);
        }
    }

    // The lines of the output that are child phase lines. A line past the
    // bound is skipped before any copy of it is made (#1369 review minor 2),
    // so a child that writes one huge line costs no extra memory here.
    private static List<string> PhaseLines(string output)
    {
        List<string> lines = [];
        foreach (Range range in output.AsSpan().Split('\n'))
        {
            if (range.GetOffsetAndLength(output.Length).Length > MaxPhaseLineChars)
            {
                continue;
            }

            string line = output[range].TrimEnd('\r');
            if (line.Length < MaxPhaseLineChars && line.StartsWith(ChildPhasePrefix, StringComparison.Ordinal) && line[^1] is 's'
                && line[ChildPhasePrefix.Length..].All(static c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or ' '))
            {
                lines.Add(line);
            }
        }

        return lines;
    }

    // The child's exit and output (Failure null), or the SY-SANDBOX failure
    // of a child that could not be started under its plan.
    internal sealed record Ran(BuildProcessResult? Result, LoadOutcome.Failed? Failure);

    private sealed class ToolAssemblyScope(string path, ToolAssemblyScope? previous) : IDisposable
    {
        public string Path { get; } = path;

        // Only the innermost scope restores its predecessor: a dispose out
        // of order or twice leaves the flow's current scope as it is.
        public void Dispose()
        {
            if (!ReferenceEquals(_toolAssembly.Value, this))
            {
                return;
            }

            _toolAssembly.Value = previous;
        }
    }
}
