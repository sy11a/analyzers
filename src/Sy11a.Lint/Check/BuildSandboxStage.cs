using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// Decision 0009's pre-build stage, in its own class: CheckPipeline sits at its
// SYA0103 coupling ceiling, so the sandbox decision, the sandboxed restore and
// the post-restore closure check live here instead of growing the pipeline's
// coupled-type budget. The stage decides the sandbox once (before any build),
// restores with the same target and -p: switches the build will use, verifies
// the restored policy closure, and hands the pipeline a request stamped with
// the `sandbox:` line and the read-only binds; any problem is fail-closed
// (SY-SANDBOX / SY-BUILD / SY-TRUST / SY-MANIFEST, exit 2) before any build
// runs.
internal static class BuildSandboxStage
{
    // Decision 0009: the `sandbox:` line text of an unsandboxed platform build.
    // The same constant decides when FinalizeReportAsync asks ReportBuilder for
    // the note finding, so the line and the note cannot disagree.
    internal const string UnsandboxedPlatformLine = "none (platform)";

    // The stage's one entry point, in decision 0009's order: the sandbox
    // decision (a problem comes back with the decision's line), the
    // restore's $HOME plan (#962: prepared once, here, so the restore
    // sandbox, the post-restore closure check, the build's sandbox and
    // the report all follow the same RestoreHome), the restore (a problem
    // comes back), the post-restore closure check (a problem comes back),
    // else the stamped request with the decision's sandbox and line. The
    // gate's own files the build loads (the logger, the targets, the
    // profile's policy copies; GateFilesCheck, #1369) are hash-checked after
    // the closure check, right before the build plan: a mismatch is the
    // run's SY-TRUST problem, no build. The
    // returned Request is always the stamped one when the decision had no
    // problem.
    internal static async Task<SandboxPreparation> PrepareAsync(BuildRequest request, string buildDir, CancellationToken ct)
    {
        // #1368 C8: the sandbox decision, the restore and the closure gate are
        // each a `phase:` line on stderr (report only).
        (SandboxDecision decision, BuildRequest stamped) = await PhaseTiming.TimeAsync(
            "sandbox",
            async () => await DecideSandboxAsync(request, buildDir, BuildSandboxProbe.IsSupportedPlatform, ct).ConfigureAwait(false)).ConfigureAwait(false);
        if (decision.Problem is not null)
        {
            return new SandboxPreparation(stamped, decision.Sandbox, decision.Line, decision.Problem);
        }

        RestoreHome? home = PrepareHome(stamped, buildDir, decision, out ToolProblem? homeProblem);
        if (homeProblem is not null)
        {
            return new SandboxPreparation(stamped, decision.Sandbox, decision.Line, homeProblem);
        }

        BuildRequest effective = StampHttpCacheShape(StampEffectivePackagesRoot(stamped, home), home);
        ToolProblem? restoreProblem = await PhaseTiming.TimeAsync(
            "restore",
            async () => await RestoreAsync(effective, buildDir, decision, home, ct).ConfigureAwait(false)).ConfigureAwait(false);
        if (restoreProblem is not null)
        {
            return new SandboxPreparation(effective, decision.Sandbox, decision.Line, restoreProblem);
        }

        if (PhaseTiming.Time("trust", () => PostRestoreClosureGate.Verify(effective, home) ?? GateFilesCheck.Verify(effective)) is { } closureProblem)
        {
            return new SandboxPreparation(effective, decision.Sandbox, decision.Line, closureProblem);
        }

        // #1374: the restore ran repository targets with `buildDir` writable,
        // and it is the build's own run directory (the logger's record, the
        // compiler's SARIF files). It is cleared here, after the restore and
        // its checks and before the build plan, so nothing the restore left
        // there reaches the build or the evidence reader.
        if (ClearRunDirectory(buildDir) is { } clearProblem)
        {
            return new SandboxPreparation(effective, decision.Sandbox, decision.Line, clearProblem);
        }

        BuildSandbox? buildSandbox = BuildPlanWithHome(effective, buildDir, decision, home, out ToolProblem? planProblem);
        if (planProblem is not null)
        {
            return new SandboxPreparation(effective, decision.Sandbox, decision.Line, planProblem);
        }

        return new SandboxPreparation(effective, buildSandbox, decision.Line, Problem: null);
    }

    // #1374: the run directory, deleted and created again empty - before the
    // first build (ClearRunDirectory) and between the two build attempts
    // (BuildRetry). The build needs nothing from it that an earlier step put
    // there: the restore's outputs live in the repository's obj/ and the
    // run's packages root, the restore's $HOME throwaways hang off the run's
    // temp root (RequireTheThrowawayOutlivesTheBuildDirectory), the targets
    // and inject files are elsewhere too, and the build creates its own
    // http-cache directory (BuildRunner.RunAsync). A delete or create that
    // fails (the restore took the write bit away, a file cannot be removed)
    // is never ignored: it is the BuildSandboxException the caller reports
    // as SY-SANDBOX, exit 2, naming the path, and is not retried. A missing
    // directory is nothing to clear.
    //
    // #1404: the restore (before the first clear) and the first build
    // (before the retry's reset) ran repository code that may have swapped
    // a parent of the run directory for a link, and the recursive delete
    // follows the parent's spelling; the parent must resolve to its own
    // spelling first, or nothing is deleted (BuildSandboxException). A run
    // directory that is itself a link is no such case: the delete removes
    // the link, never its target. A run directory without a parent (the
    // file system root, an empty path) has no parent to prove, and is
    // refused rather than cleared.
    internal static void ResetRunDirectory(string buildDir)
    {
        string parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(buildDir)) is { Length: > 0 } directoryName
            ? directoryName
            : throw new BuildSandboxException(
                $"the run directory {buildDir} has no parent directory; the gate deletes it and creates it again by its spelling before the build and cannot prove where that spelling leads, so it refuses to clear it (decision 0009, #1404)");
        PathSpelling.RequireResolvesAsOwnSpelling(
            parent,
            "the run directory's parent",
            $"the gate deletes the run directory {buildDir} and creates it again by that spelling before the build");
        try
        {
            Directory.Delete(buildDir, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
            // Nothing to clear; it is created below.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BuildSandboxException($"the run directory {buildDir} could not be cleared before the build: {ex.Message} (#1374)", ex);
        }

        try
        {
            _ = Directory.CreateDirectory(buildDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BuildSandboxException($"the run directory {buildDir} could not be created again before the build: {ex.Message} (#1374)", ex);
        }
    }

    // #1374: the clear before the first build, its failure the stage's
    // SY-SANDBOX problem (exit 2, no build).
    private static ToolProblem? ClearRunDirectory(string buildDir)
    {
        try
        {
            ResetRunDirectory(buildDir);
            return null;
        }
        catch (BuildSandboxException ex)
        {
            return new ToolProblem("SY-SANDBOX", ex.Message);
        }
    }

    // #1369: the sandbox the project-graph read runs under - the restore's
    // plan, prepared by the same steps PrepareAsync takes before its
    // restore: the decision (bwrap resolved once, the probe, the NuGet
    // chain and walked-up build files bound read-only), the $HOME plan
    // (read-only real $HOME, per-run throwaways) and BuildSandboxPlan
    // .ForRestore over `runDir`, the one writable run directory. The graph
    // read executes repository targets, so it gets what the restore gets:
    // nothing it starts outlives it, it cannot write the tool directory,
    // the per-run targets copy or $HOME, and on Linux it never runs
    // without the sandbox - a decision or plan that cannot provide it is
    // the Problem (SY-SANDBOX), fail closed. A null Sandbox with no
    // Problem is the unsupported platform alone, where the restore and
    // the build run unsandboxed too (decision 0009). The request's
    // TempRoot holds the plan's throwaway root, so the caller hands a
    // directory of its own (the build's restore creates the run's). The
    // plan is the restore's as it is, with the restore's own network
    // (pasta's namespace, #1438 part b); the graph read
    // (SandboxedGraphRead.PrepareAsync) drops it before any read (#1438),
    // so the read runs with no network at all.
    // `supportedPlatform` is null in production, which reads
    // BuildSandboxProbe.IsSupportedPlatform; a test pins the
    // unsupported-platform answer through it, as DecideSandboxAsync's does.
    internal static async Task<(BuildSandbox? Sandbox, ToolProblem? Problem)> PrepareRestorePlanAsync(BuildRequest request, string runDir, CancellationToken ct, bool? supportedPlatform = null)
    {
        (BuildSandbox? sandbox, ToolProblem? problem, _, _) = await PrepareRestorePlanWithLineAsync(request, runDir, ct, supportedPlatform).ConfigureAwait(false);
        return (sandbox, problem);
    }

    // The same plan with the decision's `sandbox:` report line ("bwrap",
    // "unavailable" for a refused decision, "none (platform)"), the line a
    // restore-stage problem reported under (PrepareAsync), so a graph-read
    // refusal's report carries the very same line - and the request the
    // plan was made from (the decision's stamps: the extra read-only binds,
    // the effective packages root), which a recheck before a later read
    // must judge against (#1396's review); the input request when no plan
    // was made.
    internal static async Task<(BuildSandbox? Sandbox, ToolProblem? Problem, string Line, BuildRequest Planned)> PrepareRestorePlanWithLineAsync(BuildRequest request, string runDir, CancellationToken ct, bool? supportedPlatform = null)
    {
        (SandboxDecision decision, BuildRequest stamped) = await DecideSandboxAsync(request, runDir, supportedPlatform ?? BuildSandboxProbe.IsSupportedPlatform, ct).ConfigureAwait(false);
        if (decision.Problem is not null || decision.Sandbox is null)
        {
            return (null, decision.Problem, decision.Line, request);
        }

        RestoreHome? home = PrepareHome(stamped, runDir, decision, out ToolProblem? homeProblem);
        if (homeProblem is not null)
        {
            return (null, homeProblem, decision.Line, request);
        }

        BuildRequest planned = StampEffectivePackagesRoot(stamped, home);
        try
        {
            return (BuildSandboxPlan.ForRestore(planned, runDir, decision.Sandbox.BubblewrapPath, RestoreNetworkOf(decision), home), null, decision.Line, planned);
        }
        catch (BuildSandboxException ex)
        {
            return (null, new ToolProblem("SY-SANDBOX", ex.Message), decision.Line, request);
        }
    }

    // RestoreHomeBinds.Prepare (#962), run before the sandbox starts: it
    // resolves and link-checks the real $HOME (M-2), tests the three
    // $HOME paths for warmth (m-5: every warm-test failure is the plan's
    // BuildSandboxException, never a raw crash), creates and seeds the
    // throwaway directories of the non-warm paths under the run directory
    // and the empty mount points in the real $HOME, and decides the warm
    // http-cache's per-run shape (R2': the overlay of the real cache when
    // the decision's bwrap is new enough and its overlay mount probes
    // clean, else the empty, unseeded throwaway). Any path that cannot be
    // prepared is the
    // same SY-SANDBOX fail-closed condition, never retried and never
    // answered with a writable real directory. The throwaway root is the
    // run's OWN directory (M-3, f8: the throwaway is the run's effective
    // packages root for the WHOLE run), never the per-attempt build dir -
    // the pipeline resets the build dir between its two build attempts,
    // and a throwaway under it would be deleted with the run's packages
    // before the retry's build sandbox mounts it. `buildDir` is that
    // per-attempt directory: the check below refuses a throwaway under it
    // (RequireTheThrowawayOutlivesTheBuildDirectory), and the
    // writable-home-root candidacy takes it as the plan's run directory
    // (#1033's rulings: the already-writable skip compares against it,
    // and R1's read-only refusal needs the plan's read-only list, which
    // Prepare computes through BuildSandboxPlan with it).
    private static RestoreHome? PrepareHome(BuildRequest stamped, string buildDir, SandboxDecision decision, out ToolProblem? problem)
    {
        problem = null;
        if (decision.Sandbox is null)
        {
            return null;
        }

        try
        {
            // The decision's resolved bwrap path rides along (#951): the
            // R2' warm http-cache gate reads `bwrap --version` of that one
            // path and probes the overlay mount with it, once per run -
            // under the restore's own network chain, the decision's
            // setpriv, unshare and pasta (#1438 part b), as the restore mounts it.
            RestoreHome home = RestoreHomeBinds.Prepare(stamped, stamped.TempRoot, buildDir, decision.Sandbox.BubblewrapPath, decision.Network);
            RequireTheThrowawayOutlivesTheBuildDirectory(home, buildDir);
            return home;
        }
        catch (BuildSandboxException ex)
        {
            problem = new ToolProblem("SY-SANDBOX", ex.Message);
            return null;
        }
        catch (TrustFailureException ex)
        {
            // #1426: an outside-$HOME packages root another account could
            // have seeded is a trust refusal, not a sandbox one.
            problem = new ToolProblem("SY-TRUST", ex.Message);
            return null;
        }
    }

    // M-3, f8 (#962): the throwaway that covers the run's packages root IS
    // the run's effective packages root - the restore wrote the run's
    // packages into it and the build sandbox mounts it read-only at its
    // $HOME path - so it must hold them for the WHOLE run. The pipeline
    // resets the per-attempt build directory between its two build
    // attempts (ResetRunDirectory): a throwaway under that
    // directory would be deleted with the run's packages before the
    // retry's build sandbox mounts it, and the run would answer
    // SY-SANDBOX ("the read-only throwaway source does not exist") plus
    // SY-NOTBUILT instead of the build it prepared. The throwaway hangs
    // off the run's own directory (the run's temp root), so the two never
    // overlap; this check makes that a named, fail-closed condition
    // instead of a convention - the warm case binds no throwaway at all
    // and is untouched.
    private static void RequireTheThrowawayOutlivesTheBuildDirectory(RestoreHome home, string buildDir)
    {
        foreach (ThrowawayBind bind in home.ThrowawayBinds)
        {
            if (!BuildSandboxPlan.PathEqualsOrUnder(bind.Source, buildDir))
            {
                continue;
            }

            throw new BuildSandboxException(
                $"the restore sandbox's throwaway for {bind.Destination} lives under the build directory {buildDir}, which the run resets between its two build attempts; the throwaway is the run's effective packages root and must outlive the retry (decision 0009, #962)");
        }
    }

    // M-3 (#962 review): when the .nuget throwaway covers the run's
    // packages root, the throwaway is the run's EFFECTIVE packages
    // root - stamped on the request's trust (TrustRoots) so the
    // post-restore closure check, the build plan and the report-time
    // location-trust reads agree on the one spelling. The warm case
    // (no covering throwaway) stamps nothing: the host's
    // Trust.PackagesRoot stays the run's root, exactly today's
    // behaviour.
    private static BuildRequest StampEffectivePackagesRoot(BuildRequest stamped, RestoreHome? home)
    {
        return home?.EffectivePackagesRoot is { } effectiveRoot
            ? stamped with { Trust = stamped.Trust.WithEffectivePackagesRoot(effectiveRoot) }
            : stamped;
    }

    // The R2' shape note on the run info (#1033): which per-run cover the
    // warm http-cache got - "overlay" (the real cache as the overlay's
    // read-only lower layer) or "fallback" (the EMPTY, unseeded
    // throwaway). Stamped once, here where PrepareHome decided it, so the
    // report and the plan cannot disagree; a run that prepared no cover
    // (a cold or partial host's covering throwaway of the three, or no
    // sandbox at all) stamps nothing - the report's `http-cache:` line is
    // absent, the byte-identical output.
    private static BuildRequest StampHttpCacheShape(BuildRequest stamped, RestoreHome? home)
    {
        string? shape;
        if (home?.HttpCacheOverlay is not null)
        {
            shape = "overlay";
        }
        else if (home?.HttpCacheThrowaway is not null)
        {
            shape = "fallback";
        }
        else
        {
            return stamped;
        }

        return stamped with { RunInfoTemplate = stamped.RunInfoTemplate with { HttpCache = shape } };
    }

    // M-3 (#962): the build's sandbox carries the same RestoreHome the
    // restore ran with - when its .nuget throwaway covers the packages
    // root, the build binds the throwaway at $HOME/.nuget read-only and
    // loads its analyzers from the packages the restore wrote. The warm
    // case binds no throwaway, and since #1023 neither case keeps the
    // decision's plan unchanged: every sandboxed build adds the real
    // $HOME read-only in the FIRST slot and carries the home reduced
    // (no throwaway binds of the three paths, no writable home roots).
    // Since N13 item 6 the warm http-cache's per-run cover does NOT ride
    // along in that reduction: the build's NuGet writes its http-cache
    // into the run's own directory, which the build's invocation names
    // through NUGET_HTTP_CACHE_PATH, so the build mounts no cover of the
    // real cache (the restore keeps its own - the shape decided in
    // PrepareHome above, never decided twice).
    private static BuildSandbox? BuildPlanWithHome(BuildRequest effective, string buildDir, SandboxDecision decision, RestoreHome? home, out ToolProblem? problem)
    {
        problem = null;
        if (decision.Sandbox is null)
        {
            return null;
        }

        try
        {
            return BuildSandboxPlan.For(effective, buildDir, decision.Sandbox.BubblewrapPath, home);
        }
        catch (BuildSandboxException ex)
        {
            problem = new ToolProblem("SY-SANDBOX", ex.Message);
            return decision.Sandbox;
        }
    }

    // Decision 0009 "Failure" (0001 R-084): the sandbox decision, and the
    // request stamped with it. On a platform the sandbox does not support the
    // build runs unsandboxed as before and the report says `sandbox: none
    // (platform)` (the note finding is ReportBuilder's). Every decision
    // without a Problem stamps its `sandbox:` line on the returned request's
    // run info template - including the unsupported-platform path, the caller
    // no longer stamps it; a decision with a Problem returns the request
    // unstamped (the fail-closed report takes its line from the decision).
    // On Linux the sandbox is mandatory - a missing bwrap or blocked user
    // namespaces is the SY-SANDBOX exit-2 condition, fail closed, decided
    // BEFORE any build runs. Otherwise the plan
    // (BuildSandboxPlan.ForWithNuGetChainAsync) resolves the effective NuGet
    // config chain on the host first (NuGetConfigBinds, decision 0009: the
    // restore and the build run under bwrap with a closed `--tmpfs /tmp`, so
    // the chain must be known before the sandbox starts) and binds every
    // trusted root plus that chain - joined by the walked-up build files -
    // read-only. The request comes back with the sandbox line and the binds
    // stamped on, so the restore plan (BuildSandboxPlan.ForRestore) sees them
    // too. A failing resolution surfaces as the same SY-SANDBOX fail-closed
    // condition, via the BuildSandboxException the plan translates it into.
    // `supportedPlatform` is `BuildSandboxProbe.IsSupportedPlatform` in
    // production; the parameter exists so a test on Linux can pin the
    // unsupported-platform decision (#489).
    internal static async Task<(SandboxDecision Decision, BuildRequest Request)> DecideSandboxAsync(BuildRequest request, string buildDir, bool supportedPlatform, CancellationToken ct)
    {
        if (!supportedPlatform)
        {
            return (
                new SandboxDecision(Sandbox: null, Line: UnsandboxedPlatformLine, Problem: null),
                request with { RunInfoTemplate = request.RunInfoTemplate with { Sandbox = UnsandboxedPlatformLine } });
        }

        // #951: bwrap is resolved ONCE, here where the sandbox decision is
        // made — BEFORE the probe runs and before any repository code runs
        // (the restore executes repository code that can plant a bwrap in
        // what it can write outside the repository; its $HOME is read-only
        // since #962, but the resolve-once rule does not depend on that).
        // The resolved full path is carried on the BuildSandbox
        // value and is the one path the probe, the restore and the build
        // start; the lookup root is the run's repository root, not the
        // build working directory, which can be a run directory outside the
        // checkout. #961: trusted now also means unwritable by the user —
        // SandboxProgramTrust's ownership check runs on the answer (the
        // program and every directory of both its chains root-owned, no
        // group/world-write bit), and the FIRST candidate that fails it
        // REFUSES the resolution (no scanning on to a later PATH entry: the
        // plant on the trusted entry is itself the attack). A refusal is
        // the SAME SY-SANDBOX fail-closed decision as a missing bwrap, the
        // refusal text as the message; a bwrap no trusted PATH entry holds
        // keeps today's message — the same SY-SANDBOX fail-closed exit-2
        // condition as a failed probe. The resolve and the probe are
        // BuildSandboxProbe.ResolveAvailableAsync since #1369, shared with
        // sy11a-arch's restore so both tools refuse with one wording.
        BubblewrapDecision bubblewrap = await BuildSandboxProbe.ResolveAvailableAsync(request.RepositoryRoot, ct).ConfigureAwait(false);
        if (!bubblewrap.TryGetPath(out string? bubblewrapPath, out string? refusal))
        {
            return (UnavailableSandboxDecision(refusal), request);
        }

        // #1438 part b: the restore runs in a network namespace of its own
        // (setpriv, unshare and pasta, resolved and probed with bwrap above); a
        // decision without them is refused here, before anything runs.
        if (bubblewrap.Network is not { } network)
        {
            return (UnavailableSandboxDecision(RestoreNetwork.MissingProgramsMessage), request);
        }

        BuildSandbox sandbox;
        IReadOnlyList<string> extraBinds;
        try
        {
            (sandbox, extraBinds) = await BuildSandboxPlan.ForWithNuGetChainAsync(request, buildDir, bubblewrapPath, ct).ConfigureAwait(false);
        }
        catch (BuildSandboxException ex)
        {
            return (UnavailableSandboxDecision(ex.Message), request);
        }

        SandboxDecision decision = new(sandbox, "bwrap", Problem: null, network);
        return (decision, StampSandboxDecision(request, decision, extraBinds));
    }

    // The decision's two stamps on the request: its `sandbox:` line on the
    // run info template and the plan's extra read-only binds.
    private static BuildRequest StampSandboxDecision(BuildRequest request, SandboxDecision decision, IReadOnlyList<string> extraBinds)
    {
        return request with
        {
            RunInfoTemplate = request.RunInfoTemplate with { Sandbox = decision.Line },
            SandboxReadOnlyBinds = extraBinds,
        };
    }

    // #482: the skipped-import check for a finished build. The logger records
    // every `<Import>` the sandbox's closed tmpfs hid, and the host has to
    // decide about them AFTER the build: the logger runs inside the sandbox
    // and cannot see the files in question, so it cannot tell a tmpfs-hidden
    // import from MSBuild's own condition. The recorder is only fed when
    // `;skippedImports` is in the logger's Parameters, which the runner sets
    // on sandboxed dotnet builds only (msbuild mode replays the binlog
    // without the flag, and unsandboxed dotnet builds on Windows / other
    // platforms never carry the flag), so the SkippedImports list is empty
    // on any non-sandboxed run and the check is moot there. Null when the
    // build ran without a sandbox (nothing was hidden) or produced no
    // evidence record.
    internal static ToolProblem? SkippedImportProblem(BuildSandbox? sandbox, Sy11a.Gate.BuildEvidence? evidence)
    {
        if (sandbox is null || evidence is null)
        {
            return null;
        }

        return SandboxSkippedImports.Problem(sandbox, evidence.SkippedImports, static path => SandboxSkippedImports.ExistsOnHost(path));
    }

    // The fail-closed sandbox decision (SY-SANDBOX, exit 2 before any build
    // runs): the sandbox cannot be provided, with the reason for the report.
    // #961: a sandbox program the ownership check refused is the same
    // fail-closed decision, the refusal text as the message; the report
    // line stays `unavailable` either way.
    private static SandboxDecision UnavailableSandboxDecision(string message) =>
        new(Sandbox: null, Line: "unavailable", Problem: new ToolProblem("SY-SANDBOX", message));

    // The problems-only report the fail-closed pre-build paths return
    // (SY-SANDBOX from the sandbox decision or from the sandboxed restore,
    // SY-BUILD from the failed restore): no projects, no evidence (the build
    // never ran), exit 2 via CheckStatus.Error.
    // Extracted so BuildAndReportWithEvidenceAsync stays under MA0051.
    internal static (CheckReport Report, Sy11a.Gate.BuildEvidence? Evidence, InjectPolicy? Inject) FailureReport(
        BuildRequest request, ToolProblem problem, string line, InjectPolicy? inject)
    {
        CheckReport report = ReportBuilder.Build(request.RepositoryRoot, [], [problem],
            trackedFiles: request.TrackedFiles, trust: request.Trust, selfPolicy: request.SelfPolicy) with
        {
            Run = request.RunInfoTemplate with { Sandbox = line },
        };
        return (report, null, inject);
    }

    // One sandbox decision: the BuildSandbox the builds run under (null =
    // unsandboxed), the `sandbox:` report line, the fail-closed problem
    // when Linux cannot provide the sandbox (decision 0009 "Failure"), and
    // (#1438 part b) the restore's network programs, setpriv, unshare and pasta,
    // resolved and probed with the bwrap - null when there is no sandbox;
    // a restore plan refuses a sandbox decision without them
    // (RestoreNetworkOf, fail closed).
    internal sealed record SandboxDecision(BuildSandbox? Sandbox, string Line, ToolProblem? Problem, RestoreNetworkPrograms? Network = null);

    // The decision's network programs for a restore plan (#1438 part b),
    // or the plan's BuildSandboxException (SY-SANDBOX) when the decision
    // carries none: a restore never runs in the host's network.
    private static RestoreNetworkPrograms RestoreNetworkOf(SandboxDecision decision)
        => decision.Network ?? throw new BuildSandboxException(RestoreNetwork.MissingProgramsMessage);

    // R-026's bound for the restore: the first attempt and one retry.
    private const int RestoreAttempts = 2;

    // Decision 0009: the trusted build runs with --no-restore, so the
    // pipeline restores first with the same target and -p: switches the
    // build will use (BuildRunner.RestoreAsync records nothing). When the
    // platform provides the sandbox the restore runs under its own sandbox
    // too (BuildSandboxPlan.ForRestore — repository code executes there,
    // so its background processes must not outlive it into the sandboxed
    // build, and since the 2026-10-28 amendment, #962, its $HOME is
    // read-only: what it may write there goes to per-run throwaway
    // directories that die with the run); a null decision.Sandbox keeps
    // the restore unsandboxed, as on the platforms without sandbox
    // support. Per R-026 (a failed build is retried once) a failed
    // restore is retried once, with the same style of stderr line the
    // build path prints; a second failure is the SY-BUILD exit-2
    // condition, fail closed before any build runs. A
    // BuildSandboxException is the SY-SANDBOX exit-2 condition instead and
    // is returned without a retry — the plan is deterministic, so a retry
    // would hit the same missing root, exactly like the build's sandbox
    // failure. A runtime bwrap failure (first output line `bwrap: ...`, e.g.
    // `open /proc/N/ns/ns failed`, possibly transient) raises the same
    // BuildSandboxException from BuildRunner, so it also returns SY-SANDBOX on
    // the first attempt and is not retried on purpose (#590). `home` is the $HOME plan PrepareAsync prepared (#962); the
    // plan construction can still fail closed (a whole tmpfs mount or the
    // root offered as a read-only bind, a writable root covering $HOME,
    // an unseeded destination under a throwaway), so it stays inside the
    // BuildSandboxException catch like the restore runs.
    private static async Task<ToolProblem?> RestoreAsync(BuildRequest request, string buildDir, SandboxDecision decision, RestoreHome? home, CancellationToken ct)
    {
        try
        {
            // Both plans carry the decision's resolved bwrap path on the
            // sandbox value (#951).
            BuildSandbox? restoreSandbox = decision.Sandbox is null
                ? null
                : BuildSandboxPlan.ForRestore(request, buildDir, decision.Sandbox.BubblewrapPath, RestoreNetworkOf(decision), home);
            // R-026: at most two attempts, one call site, so the first
            // restore and the retry cannot drift apart on an argument.
            for (int attempt = 1; ; attempt++)
            {
                BuildResult result = await BuildRunner.RestoreAsync(
                    request.Target,
                    request.TargetsPath,
                    buildDir,
                    request.BuildWorkingDirectory,
                    request.DotnetPath,
                    ct,
                    request.BuildProperties,
                    request.InjectFile,
                    restoreSandbox,
                    request.InjectProfileConfigPath).ConfigureAwait(false);
                if (result.Succeeded)
                {
                    return null;
                }

                if (attempt >= RestoreAttempts)
                {
                    return new ToolProblem("SY-BUILD", $"restore failed with exit code {result.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture)}: {FirstErrorLine(result.Output)}");
                }

                // #1389: the retry binds the same spellings again; what they
                // resolve to is checked again first.
                if (restoreSandbox is not null && home is not null)
                {
                    RestoreHomeBinds.RecheckBeforeRetry(request, buildDir, home, restoreSandbox);
                }

                // #1438 part b: the first restore ran with the run directory
                // writable, so the resolv.conf the retry binds is written
                // fresh first.
                restoreSandbox?.OwnNetwork?.RewriteResolvConf();

                await Console.Error.WriteLineAsync($"retrying restore after exit {result.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture)}", ct).ConfigureAwait(false);
            }
        }
        catch (BuildSandboxException ex)
        {
            return new ToolProblem("SY-SANDBOX", ex.Message);
        }
    }

    // The first line of the failed restore's output that carries the compiler
    // or MSBuild marker ": error "; "no error line" when the output has none,
    // so the SY-BUILD message is never empty.
    private static string FirstErrorLine(string output)
    {
        foreach (string line in output.Split('\n'))
        {
            if (line.Contains(": error ", StringComparison.Ordinal))
            {
                return line.TrimEnd('\r');
            }
        }

        return "no error line";
    }
}
