using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Cli.Profile;

// The shared profile-build step of every profile-mode run (case 0006 step 3):
// the sequence between the workspace settings and the report finalisation -
// the working-tree change, the trust setup, the msbuild resolution, the
// inject-ready short-circuit, and the build through the trusted
// `CheckPipeline` (never a copy of it). Factored out of the profile
// commands so `check --changed --workspace` and the census (R-030) run the
// same build through this one step; each command finalises the outcome into
// its own report (`ProfileReportFinalizer` for `check`, the census write for
// the census) inside the temp root's lifetime, because the finaliser reads
// the verified policy copies there.
//
// 0006 step 4 plan item 17 (S3l, review 2026-10-19): the
// `profile` argument is the overlay to apply during this build. It is
// passed in by the caller (the check action for `check`, null for the
// census) rather than read from `settings.Profile` here so the census
// measures the bare policy and never restores, guards or reads the
// profile package. Measuring through the overlay would be circular
// (the census drafts the profile, K4): a broken profile must not
// block the census that repairs it. The overlay applies to `check`
// only (review 2026-10-19).
internal static class ProfileBuild
{
    // The build itself: it runs inside the temp root's lifetime the caller
    // opened (the targets files and the temp root are the caller's, the
    // finalisation after it is the caller's too - the finaliser reads the
    // verified policy copies under the temp root, and those copies are gone
    // the moment the temp root is deleted). `mode` is the CheckRunInfo mode
    // string: "changed" for `check`; the census passes its own.
    //
    // The body the temp-root lifetime wraps: the working-tree change, the
    // trust setup, the msbuild resolution, the inject-ready short-circuit,
    // and the build. Lives in its own method so the callers stay under the
    // MA0051 60-line cap; the orchestration above is each caller's, the
    // build sequence below is the implementation.
    internal static async Task<ProfileBuildOutcome> RunBuildAsync(
        string workspaceFullPath,
        WorkspaceSettings settings,
        WorkspaceErrorReport errorReport,
        string tempRoot,
        string injectTargetsPath,
        string baseRef,
        string mode,
        string toolVersion,
        WorkspaceProfile? profile,
        CancellationToken ct)
    {
        WorkingTreeChange change = await WorkspaceChange.ComputeAsync(settings.Repository, baseRef, tempRoot, ct).ConfigureAwait(false);

        // Trust as CheckCommand.DispatchAsync resolves it: the tracked
        // files, the trust roots resolved from the repository (which is
        // also the build working directory - the build must see the
        // repository's nuget.config / global.json), and the trusted
        // dotnet. A trust failure is exit 2, caught by the shared profile
        // prologue's catch ladder.
        TrackedFiles trackedFiles = await TrackedFiles.LoadAsync(settings.Repository, ct).ConfigureAwait(false);
        TrustRoots trust = await TrustRoots.ResolveAsync(buildWorkingDirectory: settings.Repository, repositoryRoot: settings.Repository, runTempRoot: tempRoot, ct).ConfigureAwait(false);
        string dotnetPath = TrustRoots.ResolveTrustedDotnetPath(trust.NetCoreRoot);

        // 0006 step 2 round msbuild (R-002, decision 2026-10-16): `build.tool:
        // msbuild` resolves the msbuild.exe the build will run. The resolver
        // walks vswhere, then PATH, then refuses on a miss. A refusal is a
        // SY-WORKSPACE exit 2 (an msbuild refused by the gate is the same
        // shape as a malformed gate.json): the error report is written
        // through the run's error report writer and the code comes back as a
        // ProfileBuildOutcome.Exit. A successful resolution with a null /
        // empty Path or Root is also a refusal: the resolver never returns
        // null Path on success today, but the gate's contract is "no
        // unchecked MSBuild root", so a missing root fails closed here
        // rather than reaching CompilerChecks as a finding. dotnet runs
        // leave Path and Root null; the BuildRunner won't touch them.
        MsBuildPaths msBuild = await ResolveMsBuildIfRequestedAsync(settings, workspaceFullPath, errorReport, change, toolVersion, ct).ConfigureAwait(false);
        if (msBuild.IsRefusal(out int refusalExit))
        {
            return new ProfileBuildOutcome.Exit(refusalExit);
        }

        // R-023 (step 2): resolve the policy closure the inject loads in
        // the global packages folder before any other project is - the
        // resolution walks every entry even when one fails (a SY-PACKAGES
        // problem on one package still names every other missing one in
        // its own line). On a SY-PACKAGES / SY-TRUST problem here we
        // short-circuit: the inject cannot run, so the build after this
        // would just add more problems.
        PolicyOrExit readyOrExit = await ResolveAndReportPolicyProblemsAsync(
            workspaceFullPath, errorReport, tempRoot, trust, dotnetPath, change, profile, toolVersion, ct).ConfigureAwait(false);
        if (readyOrExit is not PolicyOrExit.Ready ready)
        {
            return new ProfileBuildOutcome.Exit(((PolicyOrExit.Exit)readyOrExit).ExitCode);
        }

        return await BuildAsync(
            workspaceFullPath, settings, errorReport, tempRoot,
            graphTargetsPath: Path.Combine(AppContext.BaseDirectory, "sy11a-lint.targets"),
            injectTargetsPath, change, trust, trackedFiles, dotnetPath,
            ready, msBuild.Path, msBuild.Root, mode, toolVersion, ct).ConfigureAwait(false);
    }

    // 0006 step 2 round msbuild (R-002, decision 2026-10-16): `build.tool:
    // msbuild` resolves the msbuild.exe the build will run. The resolver
    // walks vswhere, then PATH, then refuses on a miss.
    private static async Task<MsBuildPaths> ResolveMsBuildIfRequestedAsync(
        WorkspaceSettings settings,
        string workspaceFullPath,
        WorkspaceErrorReport errorReport,
        WorkingTreeChange change,
        string toolVersion,
        CancellationToken ct)
    {
        if (settings.BuildTool is not BuildTool.MsBuild)
        {
            return MsBuildPaths.None;
        }

        MsBuildResolver.Result resolved = await MsBuildResolver.LocateAsync(
            MsBuildResolver.DefaultSystemProbe(),
            MsBuildResolver.DefaultProcessProbe,
            MsBuildResolver.DefaultFileExists,
            ct).ConfigureAwait(false);

        return ToMsBuildPaths(resolved, workspaceFullPath, errorReport, change, toolVersion);
    }

    // The outcome of a resolve: the resolved msbuild path and root, or the
    // refusal report written and its exit code. The decision is synchronous
    // (no await of its own), so it lives in its own method and its unit
    // rows drive it without the resolver's process probe.
    // Internal for its unit rows.
    internal static MsBuildPaths ToMsBuildPaths(
        MsBuildResolver.Result resolved,
        string workspaceFullPath,
        WorkspaceErrorReport errorReport,
        WorkingTreeChange change,
        string toolVersion)
    {
        if (resolved.Refusal is { } refusal)
        {
            int exitCode = errorReport.WriteErrorReport(workspaceFullPath, change.BaseRef, change.BaseSha, toolVersion,
                [new ProfileProblem(refusal.Id, refusal.Message)]);
            return MsBuildPaths.Refused(exitCode);
        }

        if (string.IsNullOrEmpty(resolved.MsBuildPath) || string.IsNullOrEmpty(resolved.MsBuildRoot))
        {
            ProfileProblem problem = new(
                "SY-WORKSPACE",
                $"msbuild resolved no MSBuild path or root (path='{resolved.MsBuildPath ?? "(null)"}', root='{resolved.MsBuildRoot ?? "(null)"}'); refusing");
            int exitCode = errorReport.WriteErrorReport(workspaceFullPath, change.BaseRef, change.BaseSha, toolVersion, [problem]);
            return MsBuildPaths.Refused(exitCode);
        }

        return MsBuildPaths.Resolved(resolved.MsBuildPath, resolved.MsBuildRoot);
    }

    // Either the resolved msbuild path + root, or a "we already wrote the
    // error report, here is the exit code" flag for the caller to
    // short-circuit on. The record form avoids an out-parameter on an async
    // method and keeps the resolve vs. refusal distinction in the type
    // system.
    internal readonly record struct MsBuildPaths(string? Path, string? Root, int? RefusalExitCode)
    {
        public static readonly MsBuildPaths None = new(Path: null, Root: null, RefusalExitCode: null);

        public static MsBuildPaths Resolved(string? msBuildPath, string? msBuildRoot)
            => new(Path: msBuildPath, Root: msBuildRoot, RefusalExitCode: null);

        public static MsBuildPaths Refused(int exitCode)
            => new(Path: null, Root: null, exitCode);

        public bool IsRefusal(out int exitCode)
        {
            exitCode = RefusalExitCode ?? 0;
            return RefusalExitCode is not null;
        }
    }

    // Either an exit code (a SY-MANIFEST / SY-PACKAGES / SY-TRUST short-circuit)
    // or the resolved policy + the generated inject file paths (props and
    // globalconfig) plus the SHA-256 of the globalconfig's exact bytes. The
    // hash is the second input ConfigFileScanner needs to recognise the gate's
    // own file at scan time (maintainer 2026-10-17, plan-step2 Decisions);
    // without it every line in the file would be a SY-SEVERITY finding.
    // Avoids the out-parameter rule on async methods.
    //
    // Round 11 (ruling 2026-10-17, "findings never stop the build"): the
    // Ready record now also carries the two DEMOTED globalconfig copies
    // (path + SHA-256 of each copy's exact bytes) so ConfigFileScanner's
    // exempt-by-real-path-and-hash check covers them too.
    //
    // Step 7 R-070: InjectBannedSymbolsCopyPath/Hash carry the path and
    // SHA-256 of the <tempRoot>/house-rules/BannedSymbols.txt copy the
    // writer produced from <ws>/BannedSymbols.txt (the file the inject
    // then loads through AdditionalFiles). Both stay null when the
    // workspace has no BannedSymbols.txt - no copy, no house rules, no
    // trust entry.
    //
    // 0006 step 4 plan item 15 (S3e2 wiring): InjectProfileConfigPath/Hash
    // carry the path and SHA-256 of the <tempRoot>/profile/
    // sy11a.profile.globalconfig overlay the writer produced from the
    // guard-checked profile package. Both stay null when gate.json names
    // no profile (the common case) - no overlay, no trust entry. The
    // named-argument call sites stay readable as the record grows.
    //
    // 0006 step 4 plan item 16 (report severities): ProfileSeverities is
    // the profile's id -> lower-case severity map extracted from the
    // guard-checked text (ProfileGuard.Severities on the file the overlay
    // writer received). The on-disk overlay is demoted (error -> warning)
    // and so cannot be read for the original severities the policy layer
    // needs to render; the checked text is the source. null when gate.json
    // names no profile - no overlay, no lookup profile layer, the report
    // reads the main / test-project / bulk layers as it does today.
    private abstract record PolicyOrExit
    {
        private PolicyOrExit() { }

        internal sealed record Ready(
            PolicyResolution Policy,
            string InjectFile,
            string InjectGlobalConfigPath,
            string InjectGlobalConfigHash,
            string InjectDemotedMainConfigPath,
            string InjectDemotedMainConfigHash,
            string InjectDemotedTestProjectsConfigPath,
            string InjectDemotedTestProjectsConfigHash,
            string? InjectBannedSymbolsCopyPath = null,
            string? InjectBannedSymbolsCopyHash = null,
            string? InjectProfileConfigPath = null,
            string? InjectProfileConfigHash = null,
            IReadOnlyDictionary<string, string>? ProfileSeverities = null,
            string? InjectFileHash = null) : PolicyOrExit;

        internal sealed record Exit(int ExitCode) : PolicyOrExit;
    }

    // Returns Ready (the resolved policy + the generated inject file path) on
    // success; Exit (with the SY-MANIFEST / SY-PACKAGES / SY-TRUST exit code)
    // when the resolution failed and the caller must short-circuit. The
    // profile argument is the gate.json's `profile` block (S3c2 validated id
    // and version); null when gate.json names no profile - the overlay step
    // then returns no path, no hash, no problems and the Ready record's
    // InjectProfileConfigPath / InjectProfileConfigHash stay null.
    private static async Task<PolicyOrExit> ResolveAndReportPolicyProblemsAsync(
        string workspaceFullPath,
        WorkspaceErrorReport errorReport,
        string tempRoot,
        TrustRoots trust,
        string dotnetPath,
        WorkingTreeChange change,
        WorkspaceProfile? profile,
        string toolVersion,
        CancellationToken ct)
    {
        PolicyClosure? closure = ReadClosure(out PolicyResolution? malformed);
        if (malformed is not null)
        {
            List<ProfileProblem> profileProblems = [.. malformed.Problems
                .Select(p => new ProfileProblem(p.Id, p.Message)),
            ];
            int exitCode = errorReport.WriteErrorReport(workspaceFullPath, change.BaseRef, change.BaseSha, toolVersion, profileProblems);
            return new PolicyOrExit.Exit(exitCode);
        }

        if (closure is null)
        {
            int exitCode = errorReport.WriteErrorReport(workspaceFullPath, change.BaseRef, change.BaseSha, toolVersion,
                [new ProfileProblem("SY-MANIFEST", "sy11a-lint has no embedded policy closure; rebuild sy11a-lint against the current package")]);
            return new PolicyOrExit.Exit(exitCode);
        }

        PolicyResolution resolved = await InjectPackages.ResolveAsync(closure, trust, dotnetPath, tempRoot, ct).ConfigureAwait(false);
        if (resolved.Problems.Count > 0)
        {
            List<ProfileProblem> profileProblems = [.. resolved.Problems
                .Select(p => new ProfileProblem(p.Id, p.Message)),
            ];
            int exitCode = errorReport.WriteErrorReport(workspaceFullPath, change.BaseRef, change.BaseSha, toolVersion, profileProblems);
            return new PolicyOrExit.Exit(exitCode);
        }

        // T3: write the two generated files (sy11a.inject.props +
        // sy11a.inject.globalconfig) under tempRoot. The parent tempRoot
        // survives CheckPipeline's retry step (only tempRoot/build is wiped).
        // The workspace parameter is the operator's <ws> (R-070): the house
        // BannedSymbols.txt sits next to the manifest the gate owns, not in
        // the repository's tree.
        InjectFileWriter.WriteResult writeResult = InjectFileWriter.Write(tempRoot, resolved, workspaceFullPath);
        if (writeResult.Failed)
        {
            int exitCode = errorReport.WriteErrorReport(workspaceFullPath, change.BaseRef, change.BaseSha, toolVersion, [writeResult.Problem!]);
            return new PolicyOrExit.Exit(exitCode);
        }

        return await ApplyProfileOverlayOrExitAsync(
            profile, resolved, writeResult, workspaceFullPath, errorReport, tempRoot, dotnetPath, change, toolVersion, ct).ConfigureAwait(false);
    }

    // 0006 step 4 plan item 15 (S3e2 wiring): the profile overlay step. Runs
    // after InjectFileWriter.Write succeeded; on overlay refusal the run
    // short-circuits with the same SY-PROFILE exit 2 the other policy
    // problems use, so the operator sees one report shape. The overlay's
    // path + SHA-256 land on the Ready record (null when gate.json names no
    // profile - the helper returns no overlay, no problems). Kept in its own
    // method so ResolveAndReportPolicyProblemsAsync stays under the MA0051
    // 60-line cap: that method already covers the closure read + the
    // manifest failure + the package resolution + the write + the
    // write-failure, and adding the overlay call + its error report would
    // push it over.
    private static async Task<PolicyOrExit> ApplyProfileOverlayOrExitAsync(
        WorkspaceProfile? profile,
        PolicyResolution resolved,
        InjectFileWriter.WriteResult writeResult,
        string workspaceFullPath,
        WorkspaceErrorReport errorReport,
        string tempRoot,
        string dotnetPath,
        WorkingTreeChange change,
        string toolVersion,
        CancellationToken ct)
    {
        ProfileOverlayOutcome overlay = await ProfileOverlayStep.PrepareAsync(
            profile, resolved, tempRoot, dotnetPath, toolVersion, ct).ConfigureAwait(false);
        if (overlay.Problems.Count > 0)
        {
            int exitCode = errorReport.WriteErrorReport(workspaceFullPath, change.BaseRef, change.BaseSha, toolVersion,
                ToProfileProblems(overlay.Problems));
            return new PolicyOrExit.Exit(exitCode);
        }

        return new PolicyOrExit.Ready(
            resolved,
            writeResult.PropsPath!,
            writeResult.GlobalConfigPath!,
            writeResult.GlobalConfigHash!,
            writeResult.DemotedMainConfigPath!,
            writeResult.DemotedMainConfigHash!,
            writeResult.DemotedTestProjectsConfigPath!,
            writeResult.DemotedTestProjectsConfigHash!,
            writeResult.BannedSymbolsCopyPath,
            writeResult.BannedSymbolsCopyHash,
            overlay.Path,
            overlay.Hash,
            overlay.Severities,
            writeResult.PropsHash);
    }

    // Confirms a targets file ships next to the assembly and matches the SHA-256 sy11a-lint was built with, raising SY-WORKSPACE on either failure.
    // Internal: the profile commands own the targets-file step themselves,
    // so the build runs inside the temp root's lifetime they open.
    internal static string RequireTargetsFile(string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, fileName);
        if (!File.Exists(path))
        {
            throw new ProfileException($"targets file not found next to assembly: {path}");
        }

        ToolProblem? problem = ToolTargetsManifest.VerifyEmbedded(AppContext.BaseDirectory, fileName);
        if (problem is not null)
        {
            throw new ProfileException($"{problem.Id}: {problem.Message}");
        }

        return path;
    }

    // Reads the embedded closure. null on a missing closure; a resolution
    // with one SY-MANIFEST problem in `malformed` when PolicyClosure throws
    // on a malformed closure; otherwise the closure itself (the caller
    // walks every package through InjectPackages and reports the
    // resolution's problems). Only the read is wrapped.
    private static PolicyClosure? ReadClosure(out PolicyResolution? malformed)
    {
        try
        {
            malformed = null;
            return PolicyClosure.ReadFromAssembly(typeof(ProfileBuild).Assembly);
        }
        catch (InvalidOperationException ex)
        {
            malformed = new PolicyResolution([], [new ToolProblem("SY-MANIFEST", ex.Message)]);
            return null;
        }
    }

    // Loads the expected projects (SY-NOTBUILT runs here as in --full) and
    // runs the build. Errors from the load step exit 2 through
    // the run's error report writer; the successful build's report and the
    // evidence / inject pair go back to the caller as Built - `check` hands
    // them to `ProfileReportFinalizer.FinalizeAsync` (the verdict pass, the
    // R-083 scan, the lookup + `ProfileReportBuilder` pair), the census reads
    // its counts from them. Profile mode passes the inject targets file
    // to the build's hook property and the generated inject file via
    // -p:Sy11aInjectFile= (T3 - 0006 step 2). The Ready record's inject files
    // route the gate's own globalconfig through
    // CheckPipeline so ConfigFileScanner can recognise it at scan time
    // (maintainer 2026-10-17, plan-step2 Decisions).
    //
    // Round 11 (ruling 2026-10-17, "findings never stop the build"): the
    // Ready record's inject files carry the two DEMOTED globalconfig copies
    // (path + SHA-256 of each copy's exact bytes) so the inject trust map
    // covers the demoted copies alongside the verified originals. The report
    // finalisation stays with `ProfileReportFinalizer` in the caller so the
    // orchestrating check action keeps under the SYA0103 coupling ceiling
    // (case 0003 R-050).
    // 0006 step 2 round msbuild (R-002): msBuildPath / msBuildRoot are
    // null for build.tool = dotnet (CompilerChecks is not consulted under
    // the MSBuild root). For build.tool = msbuild they hold the values
    // MsBuildResolver.LocateAsync returned; the BuildRunner runs msbuild
    // and CompilerChecks pins the compiler / Csc task assembly under
    // msBuildRoot.
    //
    // 0006 step 4 plan item 16 (report severities): ready.ProfileSeverities
    // rides on the Built outcome so the caller's finalisation delegate can
    // forward it to ProfileReportFinalizer.FinalizeAsync; null when gate.json
    // names no profile - the lookup reads the main / test-project / bulk
    // layers as it does today.
    private static async Task<ProfileBuildOutcome> BuildAsync(
        string workspaceFullPath,
        WorkspaceSettings settings,
        WorkspaceErrorReport errorReport,
        string tempRoot,
        string graphTargetsPath,
        string injectTargetsPath,
        WorkingTreeChange change,
        TrustRoots trust,
        TrackedFiles trackedFiles,
        string dotnetPath,
        PolicyOrExit.Ready ready,
        string? msBuildPath,
        string? msBuildRoot,
        string mode,
        string toolVersion,
        CancellationToken ct)
    {
        // #1369: the graph read runs inside the restore's sandbox, planned
        // from the profile request itself (the policy and inject copies bound
        // read-only there too), with the lint targets as its targets file.
        // Both requests carry the workspace: every sandbox of the run binds
        // it read-only (#1447, ProfileWorkspaceBind).
        BuildRequest graphRequest = BuildProfileRequest(settings.SolutionFullPath, expected: null, settings, tempRoot, graphTargetsPath, change, trust, trackedFiles, dotnetPath, ready,
            msBuildPath, msBuildRoot, mode, workspaceFullPath);
        ExpectedProjects loaded = await CheckPipeline.LoadExpectedProjectsAsync(graphRequest, ct).ConfigureAwait(false);
        if (loaded.Failure is { } loadFailure)
        {
            // #1369: a graph-read sandbox refusal keeps the `sandbox:` line
            // its report carries (null otherwise: the same report as before).
            ProfileReport error = ProfileReports.Error(change.BaseRef, change.BaseSha, toolVersion, WorkspaceErrorReport.CreatedUtc(),
                ToProfileProblems(loadFailure.Problems));
            ProfileReport failure = error with { Sandbox = loadFailure.Run?.Sandbox, };
            return new ProfileBuildOutcome.Exit(errorReport.WriteReport(workspaceFullPath, failure));
        }

        BuildRequest buildRequest = BuildProfileRequest(loaded.GraphTarget!, loaded.Expected, settings, tempRoot, injectTargetsPath, change, trust, trackedFiles, dotnetPath, ready,
            msBuildPath, msBuildRoot, mode, workspaceFullPath);
        (CheckReport report, Sy11a.Gate.BuildEvidence? evidence, InjectPolicy? inject) = await CheckPipeline.BuildAndReportWithEvidenceAsync(
            buildRequest,
            ct).ConfigureAwait(false);

        // The untracked files the build imported join the change (ProfileImportedChange): a finding anchored at a new
        // imported file is on changed lines, so a bypass declared there fails as new instead of reporting in force.
        WorkingTreeChange built = ProfileImportedChange.Widen(change, evidence, trackedFiles, settings.Repository);
        return new ProfileBuildOutcome.Built(built, report, evidence, inject, ready.ProfileSeverities);
    }

    // The pipeline request of a profile run: the same shape --full's is. The
    // run info carries the change (the mode - "changed" for `check`, the
    // census's own otherwise - the base, the changed paths); the expected set
    // comes from LoadExpectedProjectsAsync, so the
    // SY-NOTBUILT check runs as it does in --full; SelectedProjects stays
    // null (the pipeline's selected-projects branch is an affected-mode
    // shape); SelfPolicy is always off - profile mode never trusts the gated
    // repository's in-tree files; BuildProperties rides gate.json's
    // build.properties along to the build alone. Policy is the resolved
    // closure (R-023): BuildRunner consumes it via T3 once the inject is in
    // place; the request is null outside profile mode. TargetsPath is the
    // inject targets file (so both hook properties point at it) and
    // InjectFile is the generated sy11a.inject.props; null outside profile
    // mode. The Ready record's inject files carry the generated
    // sy11a.inject.globalconfig
    // (R-060) and the SHA-256 (hex) the writer
    // computed over its exact bytes (maintainer 2026-10-17); together they
    // let ConfigFileScanner recognise the gate's own file at scan time. All
    // three null outside profile mode.
    //
    // Round 11 (ruling 2026-10-17, "findings never stop the build"): the
    // Ready record's inject files carry the two DEMOTED globalconfig copies
    // (path + SHA-256 of each copy's exact bytes) the inject swaps in for
    // the matching same-named policy copy at CoreCompile; CheckPipeline
    // records them on InjectPolicy so the trust gates only exempt the
    // recorded real path + hash. null outside profile mode.
    //
    // 0006 step 2 round msbuild (R-002): the build tool and the
    // MSBuild path / root come from MsBuildResolver; null for build.tool
    // = dotnet. They live on the BuildRequest so CheckPipeline can
    // thread them to BuildRunner (for msbuild) and CompilerChecks (for
    // the compiler pin).
    //
    // 0006 step 4 plan item 15 (S3e2 wiring): InjectProfileConfigPath/Hash
    // carry the path + SHA-256 of the profile overlay
    // (<tempRoot>/profile/sy11a.profile.globalconfig) the writer produced
    // from the guard-checked profile package. Both stay null when gate.json
    // names no profile - no overlay, no trust entry, the inject targets
    // load nothing under <tempRoot>/profile/. CheckPipeline records them on
    // InjectPolicy so the bypass scan exempts the overlay by path + hash.
    private static BuildRequest BuildProfileRequest(
        string target,
        HashSet<string>? expected,
        WorkspaceSettings settings,
        string tempRoot,
        string injectTargetsPath,
        WorkingTreeChange change,
        TrustRoots trust,
        TrackedFiles trackedFiles,
        string dotnetPath,
        PolicyOrExit.Ready ready,
        string? msBuildPath,
        string? msBuildRoot,
        string mode,
        string workspace)
    {
        // SY-LAYOUT is off in profile mode: LayoutRoot and ProjectDependents are left
        // at their null defaults, and LayoutChecks reports nothing without a layout root.
        // The tests/ split is a rule for our own repositories; a profiled repository we
        // do not own is not asked to move its projects (PR #660). Should profile mode ever
        // set a layout root, note that SY-LAYOUT sits in BypassRules, so
        // ProfileReportBuilder would classify its findings as bypasses.
        return new BuildRequest(
            target,
            tempRoot,
            injectTargetsPath,
            settings.Repository,
            workspace,
            new CheckRunInfo(
                mode,
                change.BaseRef,
                change.BaseSha,
                [.. change.Lines.Files.Keys.Order(StringComparer.Ordinal)],
                FullReason: null,
                SelectedProjects: null,
                BuildSeconds: null),
            SelectedProjects: null,
            SelfPolicy: false,
            BuildWorkingDirectory: settings.Repository,
            DotnetPath: dotnetPath,
            Trust: trust,
            TrackedFiles: trackedFiles,
            ExpectedProjectsForFull: expected,
            ready.Policy,
            BuildProperties: settings.BuildProperties,
            InjectFile: ready.InjectFile,
            InjectGlobalConfigPath: ready.InjectGlobalConfigPath,
            InjectGlobalConfigHash: ready.InjectGlobalConfigHash,
            InjectDemotedMainConfigPath: ready.InjectDemotedMainConfigPath,
            InjectDemotedMainConfigHash: ready.InjectDemotedMainConfigHash,
            InjectDemotedTestProjectsConfigPath: ready.InjectDemotedTestProjectsConfigPath,
            InjectDemotedTestProjectsConfigHash: ready.InjectDemotedTestProjectsConfigHash,
            InjectBannedSymbolsCopyPath: ready.InjectBannedSymbolsCopyPath,
            InjectBannedSymbolsCopyHash: ready.InjectBannedSymbolsCopyHash,
            BuildTool: settings.BuildTool,
            MsBuildPath: msBuildPath,
            MsBuildRoot: msBuildRoot,
            InjectProfileConfigPath: ready.InjectProfileConfigPath,
            InjectProfileConfigHash: ready.InjectProfileConfigHash,
            InjectFileHash: ready.InjectFileHash);
    }

    private static IReadOnlyList<ProfileProblem> ToProfileProblems(IReadOnlyList<ToolProblem> problems)
        => [.. problems.Select(static p => new ProfileProblem(p.Id, p.Message))];
}
