using System.Globalization;

namespace Sy11a.Catalog.Cli;

// Audits a single corpus entry end-to-end: validates the entry, resolves the
// git revision (either from the corpus `ref` or the `--at` snapshot), creates
// the temp root, extracts the repository, prepares the audit artifacts (the
// `.targets` file and its companion `globalconfig`), runs the audit build, and
// collects the SARIF findings into the shared rule / failure state.
internal static class AuditRepoAuditor
{
    public static async Task<AuditOneOutcome> AuditOneAsync(
        CorpusRepositoryEntry entry,
        AuditInputs inputs,
        Dictionary<string, RuleState> ruleStates,
        Dictionary<string, List<AnalyzerFailureEntry>> crossRepoAnalyzerFailures,
        HashSet<string> catalogIdSet,
        CancellationToken cancellationToken)
    {
        RepoAuditResult? validationFailure = ValidateRepositoryEntry(entry);
        if (validationFailure is not null)
        {
            return new AuditOneOutcome(validationFailure, string.Empty);
        }

        RevisionResult revision = await ResolveRevisionAsync(entry, inputs, cancellationToken).ConfigureAwait(false);
        if (!revision.IsSuccess)
        {
            return new AuditOneOutcome(RevisionFailureResult(revision), string.Empty);
        }

        string commitSha = revision.Sha!;
        try
        {
            AuditTempRootPaths paths = CreateAuditTempRoot();
            try
            {
                RepoAuditResult result = await AuditExtractedRepositoryAsync(
                    entry,
                    revision,
                    inputs,
                    paths,
                    ruleStates,
                    crossRepoAnalyzerFailures,
                    catalogIdSet,
                    cancellationToken).ConfigureAwait(false);
                return new AuditOneOutcome(result, commitSha);
            }
            catch
            {
                RepositoryExtractor.DeleteTempRoot(paths.TempRoot);
                throw;
            }
        }
        finally
        {
            // The pinned fetch's own repository (#913) is needed only until
            // the commit is archived out of it.
            CorpusRevision.DeleteFetchedRepository(revision);
        }
    }

    private static async Task<RevisionResult> ResolveRevisionAsync(
        CorpusRepositoryEntry entry, AuditInputs inputs, CancellationToken cancellationToken)
    {
        if (inputs.AtShas is null)
        {
            return await CorpusRevision.ResolveAsync(entry, inputs.NoFetch, cancellationToken).ConfigureAwait(false);
        }

        if (!inputs.AtShas.TryGetValue(entry.Name!, out string? atSha))
        {
            return RevisionResult.RefNotFound(
                $"--at snapshot is missing a commit for repository '{entry.Name}'.");
        }
        return await CorpusRevision.RevParseCommitAsync(
            CorpusRevision.AbsoluteCorpusPath(entry.Path!),
            fetchRepository: false,
            atSha,
            $"ref '{atSha}' does not resolve to a commit",
            cancellationToken).ConfigureAwait(false);
    }

    private static RepoAuditResult? ValidateRepositoryEntry(CorpusRepositoryEntry entry)
    {
        bool hasSolution = !string.IsNullOrEmpty(entry.Solution);
        bool hasProjects = entry.Projects is { Count: > 0 };
        if (hasSolution == hasProjects)
        {
            return MisconfiguredRepositoryResult();
        }
        return !Directory.Exists(entry.Path) ? MissingPathResult(entry.Path!) : null;
    }

    private static RepoAuditResult RevisionFailureResult(RevisionResult revision)
    {
        string status = revision.FailureStatus ?? "ref-not-found";
        return new(status, 0, 0, 0, [revision.Error!], tempRoot: null, copyRoot: null);
    }

    private static RepoAuditResult MisconfiguredRepositoryResult()
        => new("misconfigured", 0, 0, 0, ["Each entry has exactly one of `solution` or `projects`."], tempRoot: null, copyRoot: null);

    private static RepoAuditResult MissingPathResult(string path)
        => new("path-missing", 0, 0, 0, [$"path '{path}' does not exist."], tempRoot: null, copyRoot: null);

    private static AuditTempRootPaths CreateAuditTempRoot()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "sy11a-catalog-audit-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(tempRoot);
        string copyRoot = Path.Combine(tempRoot, "repo");
        _ = Directory.CreateDirectory(copyRoot);
        string copyRootPrefix = copyRoot.Replace('\\', '/');
        return new AuditTempRootPaths(tempRoot, copyRoot, copyRootPrefix);
    }

    // revision: the commit is archived from the pinned fetch's gate-owned
    // bare repository (#913), named to git by GIT_DIR, else from the clone
    // at the entry's path (--no-fetch, --at).
    private static async Task<RepoAuditResult> AuditExtractedRepositoryAsync(
        CorpusRepositoryEntry entry,
        RevisionResult revision,
        AuditInputs inputs,
        AuditTempRootPaths paths,
        Dictionary<string, RuleState> ruleStates,
        Dictionary<string, List<AnalyzerFailureEntry>> crossRepoAnalyzerFailures,
        HashSet<string> catalogIdSet,
        CancellationToken cancellationToken)
    {
        List<string> errors = [];

        int extractExit = await RepositoryExtractor.ExtractRepoAsync(
            entry with { Path = revision.FetchedRepository ?? entry.Path! },
            revision.Sha!,
            paths.CopyRoot,
            revision.FetchedRepository,
            cancellationToken).ConfigureAwait(false);
        if (extractExit is not 0)
        {
            errors.Add(string.Create(CultureInfo.InvariantCulture, $"git archive exit code {extractExit}"));
            return new RepoAuditResult("extract-failed", 0, 0, 0, errors, paths.TempRoot, paths.CopyRoot);
        }

        int removedLines = RepositoryExtractor.StripRepoSeverityLines(paths.CopyRoot);
        string runDir = Path.Combine(paths.TempRoot, "run");
        _ = Directory.CreateDirectory(runDir);

        string auditTargetsPath = PrepareAuditArtifacts(inputs, paths);

        (int buildExit, string buildStdout, string buildStderr) = await AuditBuildRunner.RunBuildAsync(
            entry, paths.CopyRoot, auditTargetsPath, runDir, inputs.UsePolicy, cancellationToken).ConfigureAwait(false);
        string buildOutput = buildStdout + Environment.NewLine + buildStderr;

        return BuildRepoAuditResult(
            entry,
            paths,
            runDir,
            buildExit,
            buildOutput,
            removedLines,
            errors,
            ruleStates,
            crossRepoAnalyzerFailures,
            catalogIdSet,
            cancellationToken);
    }

    private static string PrepareAuditArtifacts(AuditInputs inputs, AuditTempRootPaths paths)
    {
        string productionGlobalconfigPath;
        string? testGlobalconfigPath;
        if (inputs.UsePolicy)
        {
            (productionGlobalconfigPath, testGlobalconfigPath) = WritePolicyConfigs(inputs.RepositoryRoot, paths.TempRoot);
        }
        else
        {
            productionGlobalconfigPath = Path.Combine(paths.TempRoot, "audit.globalconfig");
            testGlobalconfigPath = null;
            AuditBuildFiles.WriteAuditGlobalconfig(productionGlobalconfigPath, inputs.RuleIds);
        }

        string auditTargetsPath = Path.Combine(paths.TempRoot, "audit.targets");
        if (inputs.UsePolicy)
        {
            AuditBuildFiles.WriteAuditTargetsWithTestConfig(
                auditTargetsPath,
                inputs.AuditFileNames,
                inputs.AnalyzerPaths,
                productionGlobalconfigPath,
                testGlobalconfigPath!);
        }
        else
        {
            AuditBuildFiles.WriteAuditTargets(
                auditTargetsPath,
                inputs.AuditFileNames,
                inputs.AnalyzerPaths,
                productionGlobalconfigPath);
        }
        return auditTargetsPath;
    }

    private static (string productionPath, string testPath) WritePolicyConfigs(string repositoryRoot, string tempRoot)
    {
        string productionGlobalconfigPath = Path.Combine(tempRoot, "audit.policy.globalconfig");
        string testGlobalconfigPath = Path.Combine(tempRoot, "audit.policy.test.globalconfig");
        string policySourceDir = Path.Combine(repositoryRoot, "src", "Sy11a.Analyzers", "buildTransitive");
        AuditBuildFiles.TransformPolicyGlobalconfig(
            Path.Combine(policySourceDir, "Sy11a.Analyzers.globalconfig"),
            productionGlobalconfigPath,
            1000);
        AuditBuildFiles.TransformPolicyGlobalconfig(
            Path.Combine(policySourceDir, "Sy11a.Analyzers.TestProjects.globalconfig"),
            testGlobalconfigPath,
            1001);
        return (productionGlobalconfigPath, testGlobalconfigPath);
    }

    private static RepoAuditResult BuildRepoAuditResult(
        CorpusRepositoryEntry entry,
        AuditTempRootPaths paths,
        string runDir,
        int buildExit,
        string buildOutput,
        int removedLines,
        List<string> errors,
        Dictionary<string, RuleState> ruleStates,
        Dictionary<string, List<AnalyzerFailureEntry>> crossRepoAnalyzerFailures,
        HashSet<string> catalogIdSet,
        CancellationToken cancellationToken)
    {
        List<CompiledProject> projects = AuditBuildRunner.ReadManifest(runDir);
        HashSet<string> distinctProjects = [with(StringComparer.Ordinal)];
        HashSet<LocationKey> repoHitsState = [with(LocationKeyComparer.Instance)];
        HashSet<LocationKey> repoSuppressedState = [with(LocationKeyComparer.Instance)];

        RepoFindingContext ctx = new(
            entry.Name!,
            paths.CopyRootPrefix,
            ruleStates,
            crossRepoAnalyzerFailures,
            repoHitsState,
            repoSuppressedState,
            catalogIdSet,
            errors);

        foreach (CompiledProject project in projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = distinctProjects.Add(
                !string.IsNullOrEmpty(project.ProjectPath) ? project.ProjectPath : project.ProjectName);
            SarifFindingCollector.CollectFindings(project, ctx);
        }

        int findingCount = repoHitsState.Count;
        if (buildExit is not 0)
        {
            foreach (string line in AuditBuildRunner.FirstErrors(buildOutput, 10))
            {
                errors.Add(StripTempPrefix(line, paths.CopyRootPrefix));
            }
            return new RepoAuditResult(
                "build-failed",
                distinctProjects.Count,
                removedLines,
                findingCount,
                errors,
                paths.TempRoot,
                paths.CopyRoot);
        }

        return new RepoAuditResult(
            "ok",
            distinctProjects.Count,
            removedLines,
            findingCount,
            errors,
            paths.TempRoot,
            paths.CopyRoot);
    }

    private static string StripTempPrefix(string text, string copyRootPrefix)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(copyRootPrefix))
        {
            return text;
        }
        string prefix = copyRootPrefix;
        if (!prefix.EndsWith('/', StringComparison.Ordinal))
        {
            prefix += "/";
        }
        return text.Replace('\\', '/').Replace(prefix, string.Empty, StringComparison.Ordinal);
    }
}