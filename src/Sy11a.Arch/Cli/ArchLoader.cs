using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Cli;

// One reusable path for the commands that load a solution and the
// manifest: the SY-LOAD / SY-MANIFEST / SY-POLICYVERSION gate checks
// (case 0004 R-002 / 0005 R-005). The diagram, the pack and the rules
// queries all need the same artefacts, so the loader lives here and
// the commands stay one `await` away from a ready command state.
//
// `gatherUses` is true for the diagram (which draws the forbidden
// edges `UseCollector` records) and false for `pack` / `rules`, which
// only need the manifest. Skipping the gather avoids a full walk over
// every loaded project for the queries.
//
// `profile` is null in repository mode (case 0004): the manifest comes
// from the repository root and SY-POLICYVERSION is checked as today.
// `profile` is non-null in profile mode (case 0006, R-050 to R-054):
// the manifest comes from `profile.ManifestPath` (the workspace, not the
// repository root), read before the sandboxed load and judged from those
// bytes (ProfileManifestText, #1419), `profile.BuildProperties` rides to
// the loader, and
// SY-POLICYVERSION is skipped - a legacy repository has no package
// reference, and `WorkspaceSettings` checks the engine version against
// the running tool instead.
//
// On a failure the loader returns a `LoadCommandResult.Failed` with
// the exit-2 string already shaped. The caller prints the error and
// returns `Failure.ExitCode`. The project evaluation is the load's
// recorded one (LoadedSolution.Evaluation, #1369 S2b); the profile walk
// (case 0006 R-054) builds its own graph from it while it runs
// `ProjectReferenceChecks`.
internal static class ArchLoader
{
    // Repository mode (pack, rules, similar, refs, and the
    // repository-mode branch of diagram and init) passes
    // `profile: null`; profile mode passes a `ProfileLoad`.
    public static async Task<LoadCommandResult> LoadAsync(
        string targetFullPath,
        string workingDirectory,
        string repositoryRoot,
        bool gatherUses,
        ProfileLoad? profile,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFullPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);

        // #1419: profile mode's manifest is read before the sandboxed load
        // and judged from those bytes (ProfileManifestText), and the load's
        // pin holds the workspace files (SolutionLoader.LoadProfileAsync).
        ProfileManifestText? profileManifest = profile is null ? null : ProfileManifestText.Read(profile.ManifestPath);
        LoadOutcome outcome = profile is null
            ? await SolutionLoader.LoadAsync(targetFullPath, workingDirectory, repositoryRoot, globalProperties: null, workspace: null, cancellationToken).ConfigureAwait(false)
            : await SolutionLoader.LoadProfileAsync(targetFullPath, workingDirectory, repositoryRoot, profile, cancellationToken).ConfigureAwait(false);
        if (outcome is LoadOutcome.Failed loadFailure)
        {
            return new LoadCommandResult.Failed(2, loadFailure.RuleId, loadFailure.Reason);
        }

        return await LoadFromOkAsync((LoadOutcome.Ok)outcome, repositoryRoot, gatherUses, profileManifest, cancellationToken).ConfigureAwait(false);
    }

    private static Task<LoadCommandResult> LoadFromOkAsync(
        LoadOutcome.Ok ok,
        string repositoryRoot,
        bool gatherUses,
        ProfileManifestText? profile,
        CancellationToken cancellationToken)
    {
        IProjectEvaluation referenceReader = ok.Solution.Evaluation;
        try
        {
            // Side effect: trigger every project's evaluation through the
            // reader. The graph itself is not used here; the rule passes
            // and the jscpd pass do their own walks.
            _ = BuildProjectGraph(ok.Solution, referenceReader);
        }
        catch (ProjectEvaluationException evalFailure)
        {
            return Task.FromResult<LoadCommandResult>(new LoadCommandResult.Failed(2, "SY-LOAD", evalFailure.Message));
        }

        if (profile is null)
        {
            ToolProblem? policyProblem = CheckPolicyRunner.Evaluate(ok.Solution, referenceReader);
            if (policyProblem is not null)
            {
                return Task.FromResult<LoadCommandResult>(new LoadCommandResult.Failed(2, policyProblem.Id, policyProblem.Message));
            }
        }

        string manifestPath = profile is null
            ? Path.Combine(repositoryRoot, "architecture.yaml")
            : profile.ManifestPath;

        ManifestLoad manifest;
        try
        {
            manifest = profile is null
                ? ManifestReader.Read(repositoryRoot, ok.RequirePinnedManifest())
                : profile.Parse();
        }
        catch (ManifestMissingException missing)
        {
            return Task.FromResult<LoadCommandResult>(new LoadCommandResult.Failed(2, "SY-MANIFEST", missing.Message));
        }
        catch (ManifestInvalidException invalid)
        {
            return Task.FromResult<LoadCommandResult>(new LoadCommandResult.Failed(2, "SY-MANIFEST", invalid.Message));
        }

        UseCollection uses = UseCollection.Empty;
        if (gatherUses)
        {
            try
            {
                uses = UseCollector.Gather(ok.Solution, cancellationToken);
            }
            catch (ProjectEvaluationException evalFailure)
            {
                return Task.FromResult<LoadCommandResult>(new LoadCommandResult.Failed(2, "SY-LOAD", evalFailure.Message));
            }
        }

        return Task.FromResult<LoadCommandResult>(new LoadCommandResult.Ready(ok.Solution, manifest.Manifest, manifestPath, uses));
    }

    // The direct `ProjectReference` graph for SYA1001 / SYA1002. Internal so the profile walk can build
    // one with a reader it owns (case 0006 R-054).
    internal static ProjectGraph BuildProjectGraph(LoadedSolution loaded, IProjectEvaluation referenceReader)
    {
        Dictionary<string, IReadOnlyList<string>> edges = [with(StringComparer.Ordinal)];
        foreach (LoadedProject project in loaded.Projects)
        {
            string projectPath = ProcessHelpers.NormalizeFullPath(project.FilePath);
            List<string> references = [.. referenceReader.Read(project.FilePath)
                .Select(static r => ProcessHelpers.NormalizeFullPath(r.TargetPath))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
            ];
            edges[projectPath] = references;
        }

        return new ProjectGraph(edges);
    }
}
