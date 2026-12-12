using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Lint.Check;

// #1369: the lint's project-graph reads (`dotnet msbuild -t:Sy11aLintListReferences`),
// run inside the build sandbox. The read executes repository targets
// (InitialTargets, hooks, Exec, inline tasks), so it must not run on the
// host: there it could rewrite the logger the sandboxed build loads, the
// per-run targets copy or $HOME, and leave a process behind into the build.
// One instance serves one graph load (the first read, its retry and the
// full-mode closure walk): PrepareAsync decides the sandbox once - the
// restore's plan (BuildSandboxStage.PrepareRestorePlanAsync), over a run
// directory of its own under the run's temp root, with the network unshared
// (#1438) - and every read of the load runs under it, its graph directory a
// child of that run directory (DirectoryFor). The read is not a restore: it
// runs no -restore, so it needs no network, and a shared network namespace
// would let the repository targets it executes reach the host's abstract
// unix sockets (the X server with XTEST, the session manager's ICE socket)
// and have a process started outside the sandbox. A read that would need
// the network (an MSBuild SDK resolved from NuGet and not yet cached) fails,
// fail closed. On Linux a sandbox that cannot be provided fails the read
// closed with the sandbox's problem (SY-SANDBOX, AffectedException.RuleId),
// before anything of the repository ran; only the unsupported platform
// (decision 0009: its restore and build run unsandboxed too) reads on the
// host, as before.
internal sealed class SandboxedGraphRead
{
    private readonly BuildRequest _request;
    private readonly ToolProblem? _problem;
    private readonly string _readsDirectory;

    // The decision's `sandbox:` report line, which a SY-SANDBOX failure of
    // this load carries into its report (AffectedException.SandboxLine).
    private readonly string _line;

    // The request the plan was made from (the decision's stamps: the extra
    // read-only binds, the effective packages root), which the recheck
    // before a later read judges against (#1396's review).
    private readonly BuildRequest _planned;

    // The reads this instance has started (#1396's review, M2): every read
    // after the first runs repository code again under the one plan.
    private int _reads;

    // The prepared plan, the one every read and the recheck before a later
    // read use: a test pins through it that the plan does not share the
    // network (#1438).
    internal BuildSandbox? Sandbox { get; }

    private SandboxedGraphRead(BuildRequest request, BuildRequest planned, BuildSandbox? sandbox, ToolProblem? problem, string readsDirectory, string line)
    {
        _request = request;
        _planned = planned;
        Sandbox = sandbox;
        _problem = problem;
        _readsDirectory = readsDirectory;
        _line = line;
    }

    // `request` carries what the plan reads: the target (its directory and
    // NuGet chain bound read-only), the targets copy, the repository and
    // working directory (writable, as in the restore), the trust roots and,
    // in profile mode, the policy and inject files (bound read-only). Its
    // temp root is replaced by the load's own root, which holds the plan's
    // $HOME throwaways (the build's restore creates the run's own later)
    // next to the writable reads directory. An IO failure while those
    // directories or the $HOME plan are prepared is the sandbox's problem
    // (SY-SANDBOX, the BuildSandboxException path), never a crash.
    // `supportedPlatform` is null in production (BuildSandboxProbe
    // .IsSupportedPlatform); a test pins the platform answer through it.
    internal static async Task<SandboxedGraphRead> PrepareAsync(BuildRequest request, CancellationToken cancellationToken, bool? supportedPlatform = null)
    {
        string root = Path.Combine(request.TempRoot, "graph-read-" + Guid.NewGuid().ToString("N"));
        string readsDirectory = Path.Combine(root, "reads");
        BuildRequest graphRequest = request with { TempRoot = root };
        BuildSandbox? sandbox;
        ToolProblem? problem;
        string line;
        BuildRequest planned;
        try
        {
            _ = Directory.CreateDirectory(readsDirectory);
            (sandbox, problem, line, planned) = await BuildSandboxStage.PrepareRestorePlanWithLineAsync(graphRequest, readsDirectory, cancellationToken, supportedPlatform).ConfigureAwait(false);

            // #1438: the restore's plan has a network of its own (pasta's
            // namespace, part b: it fetches from NuGet); the graph read
            // fetches nothing, so the plan it keeps - the one every read
            // and the recheck use - drops it and gets `--unshare-net`
            // (BuildSandboxArguments): no network at all.
            sandbox = sandbox is null ? null : sandbox with { OwnNetwork = null };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No decision was reached: the sandbox is unavailable to this run.
            // No plan means no recheck, so `planned` is never read on this path.
            (sandbox, problem, line, planned) = (null, new ToolProblem("SY-SANDBOX", $"the graph read's sandbox could not be prepared under {root}: {ex.Message} (decision 0009)"), "unavailable", graphRequest);
        }

        return new SandboxedGraphRead(graphRequest, planned, sandbox, problem, readsDirectory, line);
    }

    // A graph directory of this load: under the sandbox's writable run
    // directory, so the read can write its *.ref.txt files there.
    internal string DirectoryFor(string name) => Path.Combine(_readsDirectory, name);

    internal async Task<ProjectGraph> ReadAsync(string target, string graphDirectory, CancellationToken cancellationToken)
    {
        if (_problem is { } problem)
        {
            throw new AffectedException(problem.Message, problem.Id, _line);
        }

        // Before the host touches the graph directory below the plan's run
        // directory again, too (#1396's review, M2). The reads of a load are
        // sequential, and the count goes up before anything can fail: a
        // first read that failed still ran or may have run repository code,
        // so the next read is rechecked as well - the safe side.
        if (Sandbox is { } sandboxPlan && _reads++ > 0)
        {
            RecheckBeforeNextRead(sandboxPlan);
        }

        PrepareGraphDirectory(graphDirectory);
        if (Sandbox is { } sandbox)
        {
            return await ReadSandboxedAsync(target, graphDirectory, sandbox, cancellationToken).ConfigureAwait(false);
        }

        return await ProjectGraphReader.RunAsync(target, graphDirectory, _request.TargetsPath, _request.BuildWorkingDirectory, _request.DotnetPath, cancellationToken).ConfigureAwait(false);
    }

    // A fresh, empty graph directory for one read (the retry's too: a first
    // read's partial *.ref.txt files never reach the second). It lies under
    // the sandbox's writable run directory; an IO failure creating it - an
    // unwritable temp root - is the read's SY-SANDBOX failure, not a crash,
    // and not retried.
    private void PrepareGraphDirectory(string graphDirectory)
    {
        try
        {
            if (Directory.Exists(graphDirectory))
            {
                Directory.Delete(graphDirectory, recursive: true);
            }

            _ = Directory.CreateDirectory(graphDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AffectedException($"the graph read's directory {graphDirectory} could not be prepared: {ex.Message} (decision 0009)", "SY-SANDBOX", _line);
        }
    }

    // #1396's review, M2: one plan serves every read of the load (the retry,
    // the full mode's per-reference reads), and each read ran repository
    // code with the plan's writable roots bound - it may have swapped a part
    // of a spelling the next bwrap binds or enters. Before every read after
    // the first, the restore retry's recheck runs over this plan
    // (RestoreHomeBinds.RecheckBeforeNextGraphRead, on the request the plan
    // was made from); a refusal is the read's
    // SY-SANDBOX failure, before the next sandbox starts. A plan without its
    // $HOME has nothing to recheck against and is refused too, fail closed.
    private void RecheckBeforeNextRead(BuildSandbox sandbox)
    {
        try
        {
            if (sandbox.RestoreHome is not { } home)
            {
                throw new BuildSandboxException("the graph read's plan carries no restore-home plan, so its spellings cannot be checked again before the next read (decision 0009, #1396)");
            }

            RestoreHomeBinds.RecheckBeforeNextGraphRead(_planned, _readsDirectory, home, sandbox);
        }
        catch (BuildSandboxException ex)
        {
            throw new AffectedException(ex.Message, "SY-SANDBOX", _line);
        }
    }

    // The sandboxed read: a sandbox that could not be built at start (a
    // read-only path missing, BuildSandboxArguments) or did not start (bwrap's
    // own `bwrap: ` line, #590) is the read's SY-SANDBOX failure - an
    // AffectedException under that id, so every caller reports it (exit 2)
    // and none retries it, the same answer the restore and the build give.
    private async Task<ProjectGraph> ReadSandboxedAsync(string target, string graphDirectory, BuildSandbox sandbox, CancellationToken cancellationToken)
    {
        try
        {
            return await ProjectGraphReader.RunAsync(target, graphDirectory, _request.TargetsPath, _request.BuildWorkingDirectory, _request.DotnetPath, sandbox, cancellationToken).ConfigureAwait(false);
        }
        catch (BuildSandboxException ex)
        {
            throw new AffectedException(ex.Message, "SY-SANDBOX", _line);
        }
    }
}
