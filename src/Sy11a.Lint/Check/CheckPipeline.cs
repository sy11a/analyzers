using System.Diagnostics;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// The build pipeline behind `check`: resolving the graph target, computing the
// expected-projects set (SY-NOTBUILT), running the trusted build once with the
// one retry today's rules allow, and finalising the report (signature trust,
// ReportBuilder). The pipeline computes CheckReport instances; it never writes
// them - the caller owns the output path and writes exactly one report per
// run. The stderr line `retrying after: <reason>` is emitted here, in the same
// place in the sequence as before the move.
internal static class CheckPipeline
{
    // Per M4 fix 11 + M4 fix 12 finding 4 + M4 fix 14 item 1: --full loads the project
    // graph for solutions and project files, and resolves a directory to the single
    // .sln/.slnx/.slnf or *.*proj file it contains (the way `dotnet build` does: a
    // single solution or project in the directory, MSBuild errors on zero or several
    // matches). The returned GraphTarget is the file both the graph reader and every
    // build invocation use, so they cannot disagree. On a graph read failure (first or
    // retry), or when the directory resolves to zero/several files, the SY-GRAPH
    // failure report is returned so the caller writes it and exits 2. The
    // expected set in --full is never empty: an empty set would silently drop
    // the SY-NOTBUILT check and a partially-built run would slip through as
    // SY-CLEAN.
    //
    // Per M4 review 4 finding 3a: every project in the expected set must be a *.csproj
    // (the brief and the language of the targets file is C# only). A .csproj that
    // turns the language off still appears here - the build either compiles it or
    // reports SY-NOTBUILT.
    //
    // Per M4 review 4 finding 3b: a .csproj target misses the transitive reference
    // closure - the graph reader lists direct references only. Walk the closure
    // one project at a time: each newly discovered .csproj becomes a fresh reader
    // target. Stop when no new project appears, or fail closed with SY-GRAPH once
    // the count exceeds 1000 projects (a sane upper bound for any single
    // repository's C# code, and the same number Roslyn's solution build uses
    // internally for the BuildManager's project count cap).
    private const int MaxFullExpectedProjects = 1000;

    //
    // #1369: `graphRequest` carries the unresolved target and what the graph
    // read's sandbox is planned from (SandboxedGraphRead): every read of the
    // load runs inside the restore's sandbox, never on the host.
    internal static async Task<ExpectedProjects> LoadExpectedProjectsAsync(
        BuildRequest graphRequest,
        CancellationToken cancellationToken)
    {
        string repositoryRoot = graphRequest.RepositoryRoot;
        bool selfPolicy = graphRequest.SelfPolicy;
        (string? graphTarget, CheckReport? resolveFailure) = ResolveGraphTarget("full", graphRequest.Target, repositoryRoot, selfPolicy);
        if (graphTarget is null)
        {
            return ExpectedProjects.Failed(resolveFailure!);
        }

        HashSet<string> expectedProjects = [with(StringComparer.Ordinal)];
        string? projectPath = TryGetProjectFilePath(graphTarget);
        if (projectPath is not null && IsCsprojPath(projectPath))
        {
            expectedProjects.Add(NormalizePath(projectPath));
        }

        SandboxedGraphRead graphRead = await SandboxedGraphRead.PrepareAsync(graphRequest with { Target = graphTarget }, cancellationToken).ConfigureAwait(false);
        ProjectGraph initialGraph;
        try
        {
            initialGraph = await ReadGraphWithRetryAsync(
                graphRead, graphTarget, graphRead.DirectoryFor("full-graph"), cancellationToken).ConfigureAwait(false);
            AddCsprojProjects(initialGraph, expectedProjects);
        }
        catch (AffectedException ex)
        {
            return ExpectedProjects.Failed(BuildGraphTargetFailureReport("full", ex, repositoryRoot, selfPolicy));
        }

        CheckReport? emptyBeforeExtend = ValidateExpectedHasCsproj(expectedProjects, repositoryRoot, selfPolicy);
        if (emptyBeforeExtend is not null)
        {
            return ExpectedProjects.Failed(emptyBeforeExtend);
        }

        // The graph reader returns one .ref.txt per project in the build - for a
        // solution, every project in the solution; for a single .csproj, that
        // project. Direct references of each project that did not have a
        // .ref.txt file written are not necessarily included; iterate on those
        // to extend the closure. Each new project becomes a fresh reader target
        // in its own subdirectory. The closure walk is bounded; over the bound
        // we fail closed with SY-GRAPH.
        List<ProjectGraph> subgraphs = [];
        CheckReport? extendFailure = await ExtendExpectedByReferencesAsync(
            initialGraph, expectedProjects, graphRead, repositoryRoot, selfPolicy,
            subgraphs, cancellationToken).ConfigureAwait(false);
        if (extendFailure is not null)
        {
            return ExpectedProjects.Failed(extendFailure);
        }

        CheckReport? emptyAfterExtend = ValidateExpectedHasCsproj(expectedProjects, repositoryRoot, selfPolicy);
        if (emptyAfterExtend is not null)
        {
            return ExpectedProjects.Failed(emptyAfterExtend);
        }

        return ExpectedProjects.Loaded(graphTarget, expectedProjects, initialGraph, subgraphs);
    }

    // SY-GRAPH when the expected set is empty. An empty set would silently drop
    // the SY-NOTBUILT check and a partially-built run would slip through as
    // SY-CLEAN, so we fail closed.
    private static CheckReport? ValidateExpectedHasCsproj(
        HashSet<string> expectedProjects,
        string repositoryRoot,
        bool selfPolicy)
    {
        if (expectedProjects.Count is not 0)
        {
            return null;
        }

        return BuildGraphTargetFailureReport(
            "full",
            new AffectedException("the project graph lists no C# projects"),
            repositoryRoot, selfPolicy);
    }

    private static void AddCsprojProjects(ProjectGraph graph, HashSet<string> expected)
    {
        foreach (string project in graph.Projects)
        {
            if (IsCsprojPath(project))
            {
                _ = expected.Add(NormalizePath(project));
            }
        }
    }

    // Walk the reference closure from `initialGraph`. Each newly discovered
    // .csproj reference becomes the target of a fresh ProjectGraphReader call
    // (in its own subdirectory, with the same retry semantics as the initial
    // read). The walk stops when no new project is found or when the expected
    // set exceeds MaxFullExpectedProjects (fail closed with SY-GRAPH). Returns
    // the failure report when the walk was halted by an unrecoverable failure -
    // the caller writes it and the run exits 2. #1369: the walk's reads run
    // in the sandbox planned from `graphRequest` (SandboxedGraphRead).
    internal static async Task<CheckReport?> TryExtendExpectedByReferencesAsync(
        ProjectGraph initialGraph,
        HashSet<string> expected,
        BuildRequest graphRequest,
        CancellationToken cancellationToken,
        List<ProjectGraph>? subgraphs = null)
    {
        SandboxedGraphRead graphRead = await SandboxedGraphRead.PrepareAsync(graphRequest, cancellationToken).ConfigureAwait(false);
        return await ExtendExpectedByReferencesAsync(
            initialGraph, expected, graphRead, graphRequest.RepositoryRoot, graphRequest.SelfPolicy,
            subgraphs, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<CheckReport?> ExtendExpectedByReferencesAsync(
        ProjectGraph initialGraph,
        HashSet<string> expected,
        SandboxedGraphRead graphRead,
        string repositoryRoot,
        bool selfPolicy,
        List<ProjectGraph>? subgraphs,
        CancellationToken cancellationToken)
    {
        // List + cursor (not Queue): the same FIFO walk order with one fewer
        // coupled type - this class sits at its SYA0103 ceiling.
        List<string> pending = [];
        HashSet<string> processedTargets = [with(StringComparer.Ordinal)];
        SeedPendingFromReferences(initialGraph, pending);

        int cursor = 0;
        while (cursor < pending.Count)
        {
            if (expected.Count > MaxFullExpectedProjects)
            {
                return BuildGraphTargetFailureReportForBound(repositoryRoot, selfPolicy);
            }

            string next = pending[cursor++];
            if (!IsCsprojPath(next))
            {
                continue;
            }

            string normalizedNext = NormalizePath(next);
            if (!expected.Add(normalizedNext))
            {
                continue;
            }

            if (!processedTargets.Add(normalizedNext))
            {
                continue;
            }

            ProjectGraph subgraph;
            try
            {
                subgraph = await ReadSubgraphAsync(normalizedNext, graphRead, cancellationToken).ConfigureAwait(false);
            }
            catch (AffectedException ex)
            {
                return BuildGraphTargetFailureReport("full", ex, repositoryRoot, selfPolicy);
            }

            subgraphs?.Add(subgraph);
            AddCsprojProjects(subgraph, expected);
            SeedPendingFromReferences(subgraph, pending);
        }

        return null;
    }

    private static void SeedPendingFromReferences(ProjectGraph graph, List<string> pending)
    {
        foreach (string project in graph.Projects)
        {
            foreach (string referenced in graph.DirectReferences(project))
            {
                if (IsCsprojPath(referenced))
                {
                    pending.Add(referenced);
                }
            }
        }
    }

    // Reads one .csproj's reference closure into a fresh subdirectory under
    // the load's reads directory. The directory is created (with a unique name) and removed at
    // the end of the call. If the reader has no .ref.txt files because the
    // project doesn't define the Sy11aLintListReferences target, the resulting
    // ProjectGraph has zero projects (the closure walk simply does not extend
    // past this project).
    private static async Task<ProjectGraph> ReadSubgraphAsync(
        string normalizedNext,
        SandboxedGraphRead graphRead,
        CancellationToken cancellationToken)
    {
        string subDir = graphRead.DirectoryFor("ref-" + Guid.NewGuid().ToString("N"));
        try
        {
            return await ReadGraphWithRetryAsync(
                graphRead, normalizedNext, subDir, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try { Directory.Delete(subDir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static CheckReport BuildGraphTargetFailureReportForBound(string repositoryRoot, bool selfPolicy)
    {
        return BuildGraphTargetFailureReport(
            "full",
            new AffectedException(
                $"the project graph exceeds {MaxFullExpectedProjects.ToString(System.Globalization.CultureInfo.InvariantCulture)} projects; fail closed"),
            repositoryRoot, selfPolicy);
    }

    // A project path is a C# project when its extension is .csproj (the brief
    // and the C# language condition in the targets file). Other *proj
    // extensions (.fsproj / .vbproj / .sqlproj / .esproj / .dcproj) are not in
    // scope for the gate: their language is not C#, the targets file is
    // suppressed, and no record is written for them. A .csproj that turns the
    // language off (an unusual configuration) still appears here and fails
    // closed at SY-NOTBUILT if the build does not produce a logger record.
    internal static bool IsCsprojPath(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        return path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);
    }

    // Per M4 fix 11: shared project-graph retry for both --affected and --full. The
    // reader runs once; on failure, the graph dir is reset and the reader runs once
    // more. The second failure (if any) propagates to the caller, which builds the
    // mode-specific SY-GRAPH report. The reader takes any path MSBuild accepts, so
    // solutions, solutions filters and individual project files all work.
    // #1369: the reads run in the sandbox planned from `graphRequest`
    // (SandboxedGraphRead), in its directory `graphDirectoryName`; a sandbox
    // that cannot be provided is not retried (the plan is deterministic).
    internal static async Task<ProjectGraph> LoadGraphWithRetryAsync(
        BuildRequest graphRequest, string graphDirectoryName,
        CancellationToken cancellationToken)
    {
        SandboxedGraphRead graphRead = await SandboxedGraphRead.PrepareAsync(graphRequest, cancellationToken).ConfigureAwait(false);
        return await ReadGraphWithRetryAsync(
            graphRead, graphRequest.Target, graphRead.DirectoryFor(graphDirectoryName), cancellationToken).ConfigureAwait(false);
    }

    private static async Task<ProjectGraph> ReadGraphWithRetryAsync(
        SandboxedGraphRead graphRead, string target, string graphDir,
        CancellationToken cancellationToken)
    {
        // The read creates (and before the retry, resets) its own graph
        // directory, so an IO failure there is the sandbox's report (#1369).
        try
        {
            return await graphRead.ReadAsync(target, graphDir, cancellationToken).ConfigureAwait(false);
        }
        catch (AffectedException ex) when (ex.IsGraphFailure)
        {
            await Console.Error.WriteLineAsync($"retrying after: SY-GRAPH: {ex.Message}", CancellationToken.None).ConfigureAwait(false);
            // The second failure (if any) propagates to the caller, which builds the
            // mode-specific SY-GRAPH report and exits 2.
            return await graphRead.ReadAsync(target, graphDir, cancellationToken).ConfigureAwait(false);
        }
    }

    // BuildAndReportAsync keeps the call sites that only need the CheckReport
    // (every pre-T2 caller); BuildAndReportWithEvidenceAsync returns the report,
    // the BuildEvidence of the build whose report it returns (so the profile
    // mode (case 0006 R-080 to R-082) can rebuild per-project compilations
    // from the Csc command lines the verdict pass needs), and the InjectPolicy
    // InjectTrustPolicy.Build computed (so profile mode can build its
    // PolicySeverityLookup against the same snapshot and hash-verified files
    // the trust inputs already used - ruling 2026-10-17, "findings never stop
    // the build"). The Inject element is null outside profile mode (no Policy,
    // no InjectGlobalConfigPath, no InjectGlobalConfigHash).

    internal static async Task<CheckReport> BuildAndReportAsync(BuildRequest request, CancellationToken cancellationToken)
    {
        (CheckReport report, _, _) = await BuildAndReportWithEvidenceAsync(request, cancellationToken).ConfigureAwait(false);
        return report;
    }

    internal static async Task<(CheckReport Report, Sy11a.Gate.BuildEvidence? Evidence, InjectPolicy? Inject)> BuildAndReportWithEvidenceAsync(
        BuildRequest request, CancellationToken cancellationToken)
    {
        string buildDir = Path.Combine(request.TempRoot, "build");
        _ = Directory.CreateDirectory(buildDir);

        // 0006 R-023/R-060: profile mode's trust input. The packages come from
        // request.Policy (the resolved-and-verified closure InjectPackages built)
        // and the inject globalconfig path is request.InjectGlobalConfigPath (set
        // once by InjectFileWriter). Both inputs are null outside profile mode,
        // so --full / --changed runs see no change.
        InjectPolicy? inject = InjectTrustPolicy.Build(request);

        // Decision 0009: the sandbox is decided once, before the first build, and
        // stamped on the run info so every report carries the `sandbox:` line. On
        // Linux without a usable sandbox the gate fails closed (SY-SANDBOX, exit 2):
        // BuildSandboxStage.PrepareAsync decides, restores (its own sandbox,
        // retried once, R-026) and runs the post-restore closure check before any
        // build runs; a problem is the fail-closed, problems-only report.
        SandboxPreparation prepared = await BuildSandboxStage.PrepareAsync(request, buildDir, cancellationToken).ConfigureAwait(false);
        if (prepared.Problem is not null)
        {
            return BuildSandboxStage.FailureReport(prepared.Request, prepared.Problem, prepared.Line, inject);
        }

        request = prepared.Request;

        (CheckReport Report, BuildOutcome Outcome) last = await BuildRetry.RunAsync(
            request, buildDir, prepared.Sandbox, inject, cancellationToken).ConfigureAwait(false);
        return (last.Report, last.Outcome.Evidence, inject);
    }

    internal static CheckReport TagReportTiming(CheckReport report, BuildOutcome outcome, Stopwatch stopwatch, string repositoryRoot)
    {
        return report with
        {
            Run = report.Run! with
            {
                BuildSeconds = RoundSeconds(stopwatch.Elapsed.TotalSeconds),
                OtherConfigurations = OtherConfigurationsOf(outcome.Evidence, repositoryRoot),
            },
        };
    }

    // Per M4 review 3 finding 1: in --full mode, every project in the solution's graph
    // must have produced a logger record. A project that "compiled" because no record
    // exists for it becomes SY-NOTBUILT. The check runs against the build outcome
    // passed in (mutating its Problems list) so it covers both the first build and
    // the retry.
    internal static void ApplyExpectedProjectsCheck(BuildOutcome outcome, HashSet<string>? expectedProjectsForFull)
    {
        if (expectedProjectsForFull is not { Count: > 0 })
        {
            return;
        }

        HashSet<string> compiledPaths = [with(StringComparer.Ordinal)];
        foreach (CompiledProject p in outcome.Projects)
        {
            string normalized = NormalizePath(p.ProjectPath ?? string.Empty);
            _ = compiledPaths.Add(normalized);
        }

        foreach (string expected in expectedProjectsForFull)
        {
            if (compiledPaths.Contains(expected))
            {
                continue;
            }

            string name = Path.GetFileNameWithoutExtension(expected);
            outcome.Problems.Add(new ToolProblem("SY-NOTBUILT", $"{name} is in the solution but did not compile"));
        }
    }

    internal static async Task<CheckReport> FinalizeReportAsync(
        BuildOutcome build,
        BuildRequest request,
        string runDir,
        InjectPolicy? inject,
        CancellationToken cancellationToken)
    {
        // Per M4 fix 24, operator decision 2026-10-10 (B): evaluate the Microsoft
        // author-signature trust for every analyzer package the built projects load,
        // before the report is assembled. The verdicts are cached per (id, version)
        // for the run (at most one `dotnet nuget verify` per package); the report
        // assembly below is synchronous and only reads the cache. 0006 R-023: a
        // profile-mode inject input pre-marks its verified copies as trusted so the
        // cache knows about them - the resolver already signature-verified the
        // Microsoft-authored ones. Round 8 (maintainer 2026-10-17): the
        // pre-trust input now carries the snapshot hash too, so the cache can
        // re-read the bytes at scan time and close the build-time swap residual.
        // The named-argument form names the snapshot dict and the token, so
        // the one overload is picked unambiguously (item 8: round 6 inserted
        // the prior parameter before ct and broke the calls that pass the
        // token positionally).
        //
        // Round 9 (security review): start each scan with an empty observed-hash
        // cache on the InjectPolicy so a file swapped between the first build
        // and the retry cannot be judged by the hash read in the previous scan.
        // PackageSignatureTrust.Cache is already constructed fresh inside
        // EvaluateAsync, so it does not need an equivalent reset.
        inject?.ResetObservedHashCache();

        // Step 7 R-070: re-read the BannedSymbols copy's bytes through the
        // same GetObservedHash mechanism the demoted copies and the inject
        // globalconfig use, and refuse a copy whose hash no longer matches
        // what the writer recorded. A mismatch means a build between the
        // snapshot and the scan swapped or removed the file - the build
        // would have read different rules than the gate validated. SY-TRUST
        // fails closed exactly as InjectPackages.cs and the existing trust
        // inputs do. The check runs once per scan (the cache is reset at
        // the top of FinalizeReportAsync) so the retry sees the current
        // bytes.
        ToolProblem? bannedSymbolsTrust = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(inject, build.Projects);

        (ToolProblem? configFileScanTrust, ConfigFileSnapshot configFiles) =
            VerifyConfigFileScanTrust(build, request, inject);

        PackageSignatureTrust.Cache signatureTrust = await PackageSignatureTrust.EvaluateAsync(
            request.Trust, request.DotnetPath, build.Projects,
            preTrustedAnalyzers: InjectTrustPolicy.TrustedAnalyzers(inject),
            ct: cancellationToken).ConfigureAwait(false);

        return AssembleFinalReport(build, request, runDir, inject, bannedSymbolsTrust, configFileScanTrust, signatureTrust, configFiles);
    }

    // Decision 0009: on a non-Linux platform the run info template carries
    // `sandbox: none (platform)` and the report gets the SY-SANDBOX note
    // finding (which never changes the exit code). Keyed on the sandbox
    // line from the decision, never on a finding Level. The selected-projects
    // branch stays in this method so FinalizeReportAsync stays under MA0051.
    private static CheckReport AssembleFinalReport(
        BuildOutcome build,
        BuildRequest request,
        string runDir,
        InjectPolicy? inject,
        ToolProblem? bannedSymbolsTrust,
        ToolProblem? configFileScanTrust,
        PackageSignatureTrust.Cache signatureTrust,
        ConfigFileSnapshot configFiles)
    {
        bool unsandboxedPlatform = string.Equals(request.RunInfoTemplate.Sandbox, BuildSandboxStage.UnsandboxedPlatformLine, StringComparison.Ordinal);
        if (request.SelectedProjects is null)
        {
            List<ToolProblem> problems = CollectFinalProblems(build.Problems, request.TrackedFiles, bannedSymbolsTrust, configFileScanTrust, signatureTrust);
            return BuildFullReport(request, build, problems, signatureTrust, runDir, inject, unsandboxedPlatform, configFiles);
        }

        return BuildSelectedProjectsReport(build, request, runDir, signatureTrust, inject, bannedSymbolsTrust, configFileScanTrust, unsandboxedPlatform, configFiles);
    }

    // Per issue #549: every AnalyzerConfigFile the compiler received is re-hashed
    // at scan time; a file that is gone, unreadable, or no longer matches the
    // compile-time hash fails closed. Per #572 the read behind that hash is the
    // only read: the bytes land in the returned snapshot, which the report below
    // scans instead of the file. Per #591 the snapshot's hash also feeds
    // PackageLocation.IsPackageFile, including the inject branch: a package
    // config file that the disk trust accepts but the snapshot's hash refuses is
    // detected here. Thin wrapper around ConfigFileScanTrustCheck +
    // PackageConfigSnapshotCheck so FinalizeReportAsync stays under the MA0051
    // 60-line cap; the two checks' problems merge into one SY-TRUST when both
    // fire.
    private static (ToolProblem? Problem, ConfigFileSnapshot ConfigFiles) VerifyConfigFileScanTrust(BuildOutcome build, BuildRequest request, InjectPolicy? inject)
    {
        ConfigFileSnapshot configFiles = new();
        ToolProblem? scanTrust = ConfigFileScanTrustCheck.Verify(
            build.Projects, requireCompileTimeHashes: request.BuildTool is BuildTool.Dotnet, snapshot: configFiles, trust: request.Trust);
        ToolProblem? snapshotTrust = PackageConfigSnapshotCheck.Verify(
            build.Projects, request.Trust, request.RepositoryRoot, request.SelfPolicy, inject, configFiles);

        return (MergeTrustProblems(scanTrust, snapshotTrust), configFiles);
    }

    // Two checks can both fail on the same scan; the caller wants one problem per
    // source. Both share the SY-TRUST id and are unrelated to the build's own
    // problems, so a merged message keeps the report a single-line tool problem
    // and the two reasons auditable in order.
    private static ToolProblem? MergeTrustProblems(ToolProblem? a, ToolProblem? b)
    {
        if (a is null)
        {
            return b;
        }

        if (b is null)
        {
            return a;
        }

        return new ToolProblem(a.Id, a.Message + "; " + b.Message);
    }

    // The full-run problem list (not the affected-mode list BuildSelectedProjectsReport
    // builds). Git problem, BannedSymbols trust problem, config-file scan-time trust
    // problem and the signature-verification gate failure (#1064) join the build's own
    // problems when present; nothing else does. Kept on its own so FinalizeReportAsync
    // stays under the MA0051 60-line cap.
    private static List<ToolProblem> CollectFinalProblems(
        IReadOnlyList<ToolProblem> buildProblems,
        TrackedFiles trackedFiles,
        ToolProblem? bannedSymbolsTrust,
        ToolProblem? configFileScanTrust,
        PackageSignatureTrust.Cache signatureTrust)
    {
        List<ToolProblem> problems = [.. buildProblems];
        if (trackedFiles.GitProblem is { } gitProblem)
        {
            problems.Add(gitProblem);
        }

        if (bannedSymbolsTrust is not null)
        {
            problems.Add(bannedSymbolsTrust);
        }

        if (configFileScanTrust is not null)
        {
            problems.Add(configFileScanTrust);
        }

        // A verification that could not run (the tool or its config failed) is the
        // gate's failure, not a verdict about an analyzer: the run exits 2 instead
        // of judging the analyzer (#1064).
        if (signatureTrust.GateProblem() is { } signatureProblem)
        {
            problems.Add(signatureProblem);
        }

        return problems;
    }

    private static CheckReport BuildFullReport(
        BuildRequest request,
        BuildOutcome build,
        List<ToolProblem> problems,
        PackageSignatureTrust.Cache signatureTrust,
        string runDir,
        InjectPolicy? inject,
        bool unsandboxedPlatform,
        ConfigFileSnapshot configFiles)
    {
        return ReportBuilder.Build(request.RepositoryRoot, build.Projects, problems, trackedFiles: request.TrackedFiles,
            trust: request.Trust, selfPolicy: request.SelfPolicy, signatureTrust: signatureTrust, evidence: build.Evidence,
            runDir: runDir, inject: inject, auditSource: MapAuditSource(request.BuildTool), msBuildRoot: request.MsBuildRoot,
            unsandboxedPlatform: unsandboxedPlatform, configFiles: configFiles,
            layoutRoot: request.LayoutRoot, projectDependents: request.ProjectDependents,
            requireCompileTimeHashes: request.BuildTool is BuildTool.Dotnet) with
        {
            Run = request.RunInfoTemplate,
        };
    }

    // The workspace-defined BuildTool is mapped onto the Report-owned
    // CompilerAuditSource at this seam: CheckPipeline is the layer that knows
    // the build tool (it ran the child process), so it translates it into the
    // shape the Report layer wants and the Report layer never sees
    // Sy11a.Gate.Workspace.BuildTool (the tool-layering architecture rule).
    private static CompilerAuditSource MapAuditSource(BuildTool buildTool)
        => buildTool is BuildTool.MsBuild ? CompilerAuditSource.MsBuild : CompilerAuditSource.Dotnet;

    private static CheckReport BuildSelectedProjectsReport(
        BuildOutcome build,
        BuildRequest request,
        string runDir,
        PackageSignatureTrust.Cache signatureTrust,
        InjectPolicy? inject,
        ToolProblem? bannedSymbolsTrust,
        ToolProblem? configFileScanTrust,
        bool unsandboxedPlatform,
        ConfigFileSnapshot configFiles)
    {
        // SelectedProjects is the precondition the caller (this method's
        // single call site in FinalizeReportAsync) checked; make the
        // dependency explicit so the compiler treats `selectedProjects`
        // as non-null on the lines below (CS8602).
        IReadOnlyList<SelectedProject> selectedProjects = request.SelectedProjects
            ?? throw new ArgumentNullException(nameof(request));

        (List<CompiledProject> selectedProjectsManifest, List<ToolProblem> notBuilt) =
            SelectedProjectsMatch.Match(selectedProjects, build.Projects);

        // SY-LAYOUT judges the direct references of the selection too (findings.md
        // "Test-support libraries"); a reference that did not compile fails closed.
        List<string> references = SelectedProjectsMatch.DirectReferencesOf(selectedProjects, request.ProjectDependents);
        (List<CompiledProject> layoutProjects, List<ToolProblem> referencesNotBuilt) =
            SelectedProjectsMatch.LayoutSet(selectedProjectsManifest, references, build.Projects);

        List<ToolProblem> problems = [.. build.Problems];
        if (bannedSymbolsTrust is not null)
        {
            problems.Add(bannedSymbolsTrust);
        }

        if (configFileScanTrust is not null)
        {
            problems.Add(configFileScanTrust);
        }

        // A verification that could not run (the tool or its config failed) is the
        // gate's failure, not a verdict about an analyzer: the run exits 2 instead
        // of judging the analyzer (#1064).
        if (signatureTrust.GateProblem() is { } signatureProblem)
        {
            problems.Add(signatureProblem);
        }

        problems.AddRange(notBuilt);
        problems.AddRange(referencesNotBuilt);

        if (request.TrackedFiles.GitProblem is { } gitProblem)
        {
            problems.Add(gitProblem);
        }

        return ReportBuilder.Build(request.RepositoryRoot, selectedProjectsManifest, problems, trackedFiles: request.TrackedFiles,
            trust: request.Trust, selfPolicy: request.SelfPolicy, signatureTrust: signatureTrust, evidence: build.Evidence,
            runDir: runDir, inject: inject, auditSource: MapAuditSource(request.BuildTool), msBuildRoot: request.MsBuildRoot,
            unsandboxedPlatform: unsandboxedPlatform, configFiles: configFiles,
            layoutRoot: request.LayoutRoot, projectDependents: request.ProjectDependents,
            layoutProjects: layoutProjects, requireCompileTimeHashes: request.BuildTool is BuildTool.Dotnet) with
        {
            Run = request.RunInfoTemplate,
        };
    }

    // A runtime bwrap failure (a first output line `bwrap: ...`, e.g.
    // `open /proc/N/ns/ns failed`, possibly transient) reaches the
    // BuildSandboxException catch below like a setup failure and is SY-SANDBOX,
    // not retried on purpose: a retry could not be told from a real build
    // failure and would hide a sandbox that does not start (#590).
    internal static async Task<BuildOutcome> RunBuildOnceAsync(
        BuildRequest request,
        string runDir,
        BuildSandbox? sandbox,
        CancellationToken cancellationToken)
    {
        // #499: the unsandboxed guard. The restore runs repository code and the
        // repository is writable, so a project could rewrite the selection
        // between the gate writing it and the build opening it, and drop
        // itself out of the build. Checked before every build attempt, so the
        // retry is checked too; the read-only bind of the run directory in
        // BuildSandboxPlan is the other layer, and on Linux that bind is what
        // closes the window: without the sandbox (every other platform) a
        // process the restore left running can still rewrite the selection
        // after this check and before MSBuild reads it. The comparison itself
        // is BuildRequest.SelectionTrustProblem (the pipeline sits at its
        // SYA0103 coupling ceiling and may not name another type).
        if (request.SelectionTrustProblem() is { } selectionProblem)
        {
            return new BuildOutcome(2, [], [selectionProblem]);
        }

        BuildResult build;
        try
        {
            build = await BuildRunner.RunAsync(
                request.BuildTool, request.Target, runDir, request.TargetsPath, request.BuildWorkingDirectory,
                request.DotnetPath, request.BuildProperties, request.InjectFile, request.InjectProfileConfigPath,
                request.MsBuildPath, sandbox, cancellationToken).ConfigureAwait(false);
        }
        // Decision 0009 "Failure": the sandbox plan is deterministic, so a setup
        // failure (a listed read-only root that does not exist) is the SY-SANDBOX
        // exit-2 condition, not a build failure a retry could recover from.
        catch (BuildSandboxException ex)
        {
            return new BuildOutcome(2, [], [new ToolProblem("SY-SANDBOX", ex.Message)]);
        }

        List<ToolProblem> evidenceProblems = [];
        string recordPath = await BinlogEvidence.ResolveEvidenceRecordAsync(request.BuildTool, build,
            Path.Combine(runDir, "build-evidence.json"), request.DotnetPath, evidenceProblems,
            request.Trust.SdkVersion, cancellationToken).ConfigureAwait(false);

        // #923: the trust mode follows the build tool, never the record (ReadAndClassifyAsync).
        BuildOutcome outcome = await ReadAndClassifyAsync(
            build, recordPath, evidenceProblems, request.BuildTool is BuildTool.Dotnet).ConfigureAwait(false);
        // #482: the import the sandbox's tmpfs hid, decided on the host from
        // the record the logger wrote (BuildSandboxStage holds the check, the
        // pipeline sits at its SYA0103 coupling ceiling). SY-SANDBOX is already
        // excluded from the retry by AnyEvidenceProblem: the sandbox plan and
        // the host's files are the same on the second attempt.
        if (BuildSandboxStage.SkippedImportProblem(sandbox, outcome.Evidence) is { } skippedImportProblem)
        {
            outcome.Problems.Add(skippedImportProblem);
        }

        return outcome;
    }

    // #923 (ruling of spec 0001, session 2026-10-27): liveLogger is true
    // exactly when the build tool is BuildTool.Dotnet - the lint ran the build
    // with its live logger, so the record carries the build-time trust-path
    // answers and the lint's trust decisions use ONLY them (gate mode, fail
    // closed: a missing entry, a null dictionary, or false keeps the raw
    // spelling). False is msbuild mode (BuildTool.Msbuild: the evidence is
    // replayed from a binlog after the build, no record), which keeps the
    // lint-time probe - the documented residual. The mode is decided here from
    // the request the pipeline holds, never from the evidence file.
    private static Task<BuildOutcome> ReadAndClassifyAsync(
        BuildResult build,
        string recordPath,
        List<ToolProblem> evidenceProblems,
        bool liveLogger)
    {
        Sy11a.Gate.BuildEvidence? evidence = Sy11a.Gate.BuildEvidenceReader.Read(recordPath, evidenceProblems);
        IReadOnlyList<CompiledProject> projects = [];
        if (evidence is not null)
        {
            projects = BuildEvidenceProjects.Build(evidence, evidenceProblems, liveLogger);
        }

        HashSet<string> knownRuleIds = SarifRuleCollector.CollectRuleIds(projects);
        IReadOnlyList<ToolProblem> classifierProblems = BuildClassifier.Classify(
            evidence, build.ExitCode, projects, knownRuleIds, build.Output);
        List<ToolProblem> problems = [.. evidenceProblems, .. classifierProblems];
        return Task.FromResult(new BuildOutcome(build.ExitCode, projects, problems, evidence, build.Output));
    }

    private static double RoundSeconds(double value) => Math.Round(value, 1, MidpointRounding.ToEven);

    // Per operator ruling 2026-10-16: other-configuration builds are listed
    // in the report, not gated. Returns null when the build produced no evidence
    // record (so the caller leaves OtherConfigurations absent and the markdown
    // writer skips the section); the lint's own CheckPipeline only ever builds
    // with a single record, so wrapping in a one-element list is fine.
    private static IReadOnlyList<RunOtherConfiguration>? OtherConfigurationsOf(
        Sy11a.Gate.BuildEvidence? evidence,
        string repositoryRoot)
    {
        if (evidence is null)
        {
            return null;
        }

        return RunOtherConfiguration.From([evidence], repositoryRoot);
    }

    internal static IReadOnlyList<RunProject> BuildRunProjects(
        string repositoryRoot,
        IReadOnlyList<SelectedProject> selected)
    {
        List<SelectedProject> ordered = [.. selected];
        ordered.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        List<RunProject> projectsList = [];
        foreach (SelectedProject s in ordered)
        {
            projectsList.Add(new RunProject(
                s.Name,
                ToRepoRelative(s.FullPath, repositoryRoot),
                s.Reason is SelectionReason.Changed ? "changed" : "dependent",
                s.Via));
        }
        return projectsList;
    }

    // The target is resolved through `BuildEntryFile.Resolve`; the resolved
    // file feeds every build and the graph reader. Shared by --full and
    // --affected (#281): the full-mode messages stay word for word, the
    // affected-mode messages use the same text with `--affected` where the full
    // one says `--full`.
    internal static (string? GraphTarget, CheckReport? Failure) ResolveGraphTarget(string mode, string targetFullPath,
        string repositoryRoot, bool selfPolicy)
    {
        if (!File.Exists(targetFullPath) && !Directory.Exists(targetFullPath))
        {
            return (null, BuildGraphTargetFailureReport(
                mode,
                new AffectedException($"--{mode} target {targetFullPath} is neither a file nor a directory"),
                repositoryRoot, selfPolicy));
        }

        try
        {
            return (BuildEntryFile.Resolve(targetFullPath), null);
        }
        catch (AffectedException ex)
        {
            return (null, BuildGraphTargetFailureReport(mode, ex, repositoryRoot, selfPolicy));
        }
    }

    // Called from LoadExpectedProjectsAsync after the graph-target resolution
    // decides whether to even start the build. Returning the project-file path
    // (for a *.*proj target) lets the loader add it to the expected set without
    // waiting for the graph reader. For a solution, the project path is null (the
    // graph reader discovers every project in the solution).
    private static string? TryGetProjectFilePath(string graphTarget)
    {
        string ext = Path.GetExtension(graphTarget);
        return !string.IsNullOrEmpty(ext) && ext.EndsWith("proj", StringComparison.OrdinalIgnoreCase)
            ? graphTarget
            : null;
    }

    private static string ToRepoRelative(string fullPath, string repositoryRoot)
    {
        try
        {
            string normalized = Path.GetFullPath(fullPath).Replace('\\', '/');
            string rootedRoot = Path.GetFullPath(repositoryRoot).Replace('\\', '/');
            if (!rootedRoot.EndsWith('/', StringComparison.Ordinal))
            {
                rootedRoot += "/";
            }

            if (normalized.StartsWith(rootedRoot, StringComparison.Ordinal))
            {
                return normalized[rootedRoot.Length..];
            }

            return normalized;
        }
        catch (ArgumentException) { return fullPath.Replace('\\', '/'); }
        catch (PathTooLongException) { return fullPath.Replace('\\', '/'); }
        catch (NotSupportedException) { return fullPath.Replace('\\', '/'); }
        catch (System.Security.SecurityException) { return fullPath.Replace('\\', '/'); }
    }

    internal static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path).Replace('\\', '/');
        }
        catch (ArgumentException) { return path.Replace('\\', '/'); }
        catch (PathTooLongException) { return path.Replace('\\', '/'); }
        catch (NotSupportedException) { return path.Replace('\\', '/'); }
        catch (System.Security.SecurityException) { return path.Replace('\\', '/'); }
    }

    // One build invocation's outcome. Problems is mutable so the expected-projects
    // check (and any future post-build adjustment) can append without rebuilding the
    // entire outcome from tuples. Evidence is the logger's BuildEvidence for this
    // build; null when the reader returned a SY-BUILDLOG tool problem (the build
    // produced no record the lint can verify against).
    internal sealed record BuildOutcome(int ExitCode, IReadOnlyList<CompiledProject> Projects, List<ToolProblem> Problems, Sy11a.Gate.BuildEvidence? Evidence = null, string BuildOutput = "");

    // SY-GRAPH tool-problem report for the resolver (or any other path that
    // does not yet know the base ref / sha / changed files). The mode is the
    // only thing the report knows about the run at this point, so CheckRunInfo
    // carries that and the rest stays null — the same shape the full-mode
    // reports had.
    // #1369: a graph-read sandbox refusal carries the run's `sandbox:` line
    // (AffectedException.SandboxLine), as the restore stage's refusal does.
    internal static CheckReport BuildGraphTargetFailureReport(string mode, AffectedException ex, string repositoryRoot, bool selfPolicy)
    {
        CheckReport report = BuildModeFailureReport(mode, ex.RuleId, ex.Message, repositoryRoot, selfPolicy);
        return report with { Run = report.Run! with { Sandbox = ex.SandboxLine } };
    }

    // Per #499: the affected run's workspace problem, every refusal that stops
    // the run before the build: a base directory outside the repository, a
    // symbolic link on the run path, a Directory.Solution.props /
    // Directory.Solution.targets / NuGet.config / global.json sitting between
    // the run's own selection directory and that base, a selection the gate
    // wrote but cannot hash, and an IO failure while the run directory or the
    // selection is written. No build ran, so the report has exactly the shape
    // BuildGraphTargetFailureReport produces (no projects, no run facts beyond
    // the mode); only the problem id differs, so the caller writes it and the
    // run exits 2.
    internal static CheckReport BuildWorkspaceFailureReport(string mode, string message, string repositoryRoot, bool selfPolicy)
        => BuildModeFailureReport(mode, "SY-WORKSPACE", message, repositoryRoot, selfPolicy);

    // The pre-build failure reports share one shape: one tool problem, no
    // projects, run facts reduced to the mode. Only the rule id and the
    // message differ.
    private static CheckReport BuildModeFailureReport(string mode, string ruleId, string message, string repositoryRoot, bool selfPolicy)
    {
        List<ToolProblem> problems = [new ToolProblem(ruleId, message)];
        return ReportBuilder.Build(repositoryRoot, [], problems, selfPolicy: selfPolicy) with
        {
            Run = new CheckRunInfo(mode, BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: null),
        };
    }
}
