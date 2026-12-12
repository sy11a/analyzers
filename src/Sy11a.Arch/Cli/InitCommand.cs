using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Gate;
using Sy11a.Gate.FileTree;

namespace Sy11a.Arch.Cli;

// `sy11a-arch init` (case 0004 Shape 4). The flow is:
//
//   1. Refuse (exit 2) when `architecture.yaml` already exists at the
//      manifest's home (Shape 0004). In profile mode (case 0006, R-050)
//      that home is the workspace, not the repository root: gate.json's
//      SolutionFullPath of the legacy repository replaces the positional
//      target. The workspace MUST NOT be inside the repository (R-001,
//      R-004), and nothing is written in the repository's tree.
//   2. Load the solution. A load failure ends with exit 2 (0003 R-031,
//      plan Decision 7).
//   3. Draft: uses, source namespaces, cycles (exit 2 on cycles),
//      layers, rules, metric debt.
//   4. Self-check (parse + decide + evaluate).
//   5. Write the file on success; print the summary the task lists.
//
// The repository and profile flows differ only in steps 1 and 2 (target +
// manifest path + build properties); steps 3-5 are shared and live in
// `DraftWriteAndReportAsync` so the two flows stay in lockstep.
internal static class InitCommand
{
    public static async Task<int> RunAsync(string? target, string? workspace, CancellationToken cancellationToken)
    {
        if (workspace is not null)
        {
            return await RunProfileAsync(workspace, cancellationToken).ConfigureAwait(false);
        }

        return await RunInRepositoryAsync(target, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> RunInRepositoryAsync(string? target, CancellationToken cancellationToken)
    {
        string workingDirectory = Directory.GetCurrentDirectory();
        target ??= workingDirectory;

        TargetResolution targetResolution = await ResolveTargetAsync(target, workingDirectory, cancellationToken).ConfigureAwait(false);
        if (targetResolution.ExitCode is not 0)
        {
            return targetResolution.ExitCode;
        }

        ManifestPathResolution manifestResolution = await ResolveManifestPathAsync(targetResolution.TargetFullPath, cancellationToken).ConfigureAwait(false);
        if (manifestResolution.ExitCode is not 0)
        {
            return manifestResolution.ExitCode;
        }

        LoadOutcome.Ok? loadedOk = await LoadOrReportAsync(targetResolution.TargetFullPath, workingDirectory, manifestResolution.RepositoryRoot, globalProperties: null, workspace: null, cancellationToken).ConfigureAwait(false);
        if (loadedOk is null)
        {
            return 2;
        }

        return await DraftWriteAndReportAsync(loadedOk.Solution, manifestResolution.ManifestPath, manifestResolution.RepositoryRoot, profileMode: false, cancellationToken).ConfigureAwait(false);
    }

    // Profile mode (case 0006, R-050, R-050a): the workspace holds gate.json and
    // the manifest; the solution comes from gate.json, and the build properties
    // ride along to the restore / MSBuildWorkspace. Nothing is written in
    // the repository: the draft goes to <ws>/architecture.yaml, and a
    // manifest that exists — at the pre-check, or one that appears before
    // the no-replace move of the shared write — is exit 2, as in the
    // repository flow.
    private static async Task<int> RunProfileAsync(string workspace, CancellationToken cancellationToken)
    {
        ProfileWorkspaceSettings? profile = await ProfileWorkspace.LoadAsync(workspace, cancellationToken).ConfigureAwait(false);
        if (profile is null)
        {
            return 2;
        }

        string manifestPath = ManifestLocation.PathFor(profile.Settings.Repository, profile.WorkspaceFullPath);
        if (await RefuseExistingManifestAsync(manifestPath).ConfigureAwait(false))
        {
            return 2;
        }

        string workingDirectory = Directory.GetCurrentDirectory();
        LoadOutcome.Ok? loadedOk = await LoadOrReportAsync(profile.Settings.SolutionFullPath, workingDirectory, profile.Settings.Repository, profile.Settings.BuildProperties, profile.WorkspaceFullPath, cancellationToken).ConfigureAwait(false);
        if (loadedOk is null)
        {
            return 2;
        }

        // In profile mode the manifest is drafted into the workspace, but the
        // repository the draft describes is the consumer's: its root is the
        // boundary of the depth of inheritance.
        // #1447: nothing goes into a workspace that is no longer the one
        // the load's sandboxes pinned (WorkspacePinRecord).
        if (WorkspacePinRecord.MovedRefusal(profile.WorkspaceFullPath) is { } moved)
        {
            await Console.Error.WriteLineAsync($"sy11a-arch: SY-SANDBOX: {moved}", CancellationToken.None).ConfigureAwait(false);
            return 2;
        }

        return await DraftWriteAndReportAsync(loadedOk.Solution, manifestPath, profile.Settings.Repository, profileMode: true, cancellationToken).ConfigureAwait(false);
    }

    // The shared tail (steps 3-5): draft, self-check, write. A cycle failure
    // or a self-check failure is exit 2 and nothing is written; a successful
    // self-check goes straight to the shared link-safe write in its
    // no-replace mode (#880 review): the run's load, draft and self-check
    // span minutes, and a manifest planted mid-run meets the move itself —
    // the move refuses the taken target instead of renaming over it, so the
    // refuse-to-clobber contract of the old CreateNew write cannot be raced —
    // and a link on the way or a checkout that cannot hold the file is exit 2
    // as well, with the one wording of every gate.
    //
    // `profileMode` controls two behaviors (case 0006 R-050a): the drafter
    // records cycles as `debt: true` rules instead of returning a cycle
    // failure, and the self-check runs the DependencyAnalyzer with the
    // profile-mode cycle rule so those recorded cycles are not SYA0003.
    // Normal mode keeps 0003 R-070's cycle failure and the plain self-check.
    //
    // `repositoryRoot` is the repository the draft describes: the boundary of
    // the depth of inheritance the drafter and the self-check measure with.
    private static async Task<int> DraftWriteAndReportAsync(LoadedSolution loaded, string manifestPath, string repositoryRoot, bool profileMode, CancellationToken cancellationToken)
    {
        DraftOutcome draftOutcome = await InitDrafter.DraftAsync(loaded, profileMode, cancellationToken, repositoryRoot).ConfigureAwait(false);
        if (draftOutcome is DraftOutcome.CycleFailure cycleOutcome)
        {
            await ReportCyclesAsync(cycleOutcome).ConfigureAwait(false);
            return 2;
        }

        DraftOutcome.Ok okDraft = (DraftOutcome.Ok)draftOutcome;
        InitDraft draft = okDraft.Draft;
        IReadOnlyList<Use> uses = okDraft.Uses;

        // R-050a: in profile mode the cycles the drafter recorded as debt
        // are listed on stderr exactly like normal mode's cycle failure.
        // Nothing else in the flow prints them, so the operator sees them.
        if (profileMode)
        {
            await ReportCyclesAsync(new DraftOutcome.CycleFailure(draft.CycleMessages ?? [])).ConfigureAwait(false);
        }

        int selfCheckExit = await SelfCheckAndReportAsync(loaded, draft, uses, profileMode, repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (selfCheckExit is not 0)
        {
            return selfCheckExit;
        }

        // #880 (review): the draft goes through the shared link-safe write
        // in its no-replace mode, so a link on the manifest's way below the
        // repository root — or a checkout that cannot hold the file — is
        // the one refusal of every gate, and a manifest that appeared
        // mid-run is refused by the move itself, a problem of the run and
        // not a crash of the tool.
        TreeWriteRefusal? refusal = WriteManifest(manifestPath, InitYamlWriter.Write(draft), repositoryRoot);
        if (refusal is not null)
        {
            await Console.Error.WriteLineAsync("sy11a-arch: " + ManifestRefusalLine(manifestPath, refusal), cancellationToken).ConfigureAwait(false);
            return 2;
        }

        Console.WriteLine($"sy11a-arch: drafted {manifestPath}");
        Console.WriteLine($"  layers: {draft.Layers.Count}");
        Console.WriteLine($"  rules: {draft.Rules.Count}");
        Console.WriteLine($"  metric_debt: {draft.MetricDebt.Count} entries");
        return 0;
    }

    private static async Task<TargetResolution> ResolveTargetAsync(string target, string workingDirectory, CancellationToken cancellationToken)
    {
        _ = workingDirectory;
        string targetFullPath = Path.GetFullPath(target);
        if (Directory.Exists(targetFullPath) || File.Exists(targetFullPath))
        {
            return new TargetResolution(targetFullPath, 0);
        }

        await Console.Error.WriteLineAsync($"sy11a-arch: target not found: {target}", cancellationToken).ConfigureAwait(false);
        return new TargetResolution(targetFullPath, 2);
    }

    private static async Task<ManifestPathResolution> ResolveManifestPathAsync(string targetFullPath, CancellationToken cancellationToken)
    {
        // #881: a target named through a folder link inside the repository
        // is a tool error, not a root outside the repository.
        TargetRepositoryRootResult resolvedRoot = RepositoryRoot.ResolveForTarget(targetFullPath);
        if (!resolvedRoot.TryResolve(out string? repositoryRoot, out string? rootRefusal))
        {
            await Console.Error.WriteLineAsync($"sy11a-arch: {rootRefusal}", cancellationToken).ConfigureAwait(false);
            return new ManifestPathResolution(string.Empty, string.Empty, 2);
        }

        string manifestPath = Path.Combine(repositoryRoot, "architecture.yaml");
        if (await RefuseExistingManifestAsync(manifestPath).ConfigureAwait(false))
        {
            return new ManifestPathResolution(manifestPath, repositoryRoot, 2);
        }

        return new ManifestPathResolution(manifestPath, repositoryRoot, 0);
    }

    // A failure the restore sandbox or the build-host pin raised names its
    // SY-SANDBOX id (#1369); a plain load failure keeps today's line.
    // `workspace` is the profile workspace the load's sandboxes bind
    // read-only (#1447), null in repository mode.
    private static async Task<LoadOutcome.Ok?> LoadOrReportAsync(string targetFullPath, string workingDirectory, string repositoryRoot, IReadOnlyDictionary<string, string>? globalProperties, string? workspace, CancellationToken cancellationToken)
    {
        LoadOutcome outcome = await SolutionLoader.LoadAsync(targetFullPath, workingDirectory, repositoryRoot, globalProperties, workspace, cancellationToken).ConfigureAwait(false);
        if (outcome is LoadOutcome.Failed failure)
        {
            string detail = failure.RuleId is LoadOutcome.LoadRuleId ? failure.Reason : $"{failure.RuleId}: {failure.Reason}";
            await Console.Error.WriteLineAsync($"sy11a-arch: load failed: {detail}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }

        return (LoadOutcome.Ok)outcome;
    }

    private static async Task ReportCyclesAsync(DraftOutcome.CycleFailure cycles)
    {
        foreach (string cycle in cycles.Messages)
        {
            await Console.Error.WriteLineAsync("namespace cycle: " + cycle, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<int> SelfCheckAndReportAsync(LoadedSolution loaded, InitDraft draft, IReadOnlyList<Use> uses, bool profileMode, string repositoryRoot, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> selfCheckFailures = await InitSelfCheck.CheckAsync(loaded, draft, uses, profileMode, cancellationToken, repositoryRoot).ConfigureAwait(false);
        if (selfCheckFailures.Count is 0)
        {
            return 0;
        }

        await Console.Error.WriteLineAsync($"sy11a-arch: self-check failed ({selfCheckFailures.Count} failures); init refused to write", cancellationToken).ConfigureAwait(false);
        for (int i = 0; i < selfCheckFailures.Count && i < 20; i++)
        {
            await Console.Error.WriteLineAsync($"  - {selfCheckFailures[i]}", cancellationToken).ConfigureAwait(false);
        }

        return 2;
    }

    // The refuse-to-clobber contract's one wording: spoken at the
    // top-of-run pre-check of both flows, and again by the no-replace
    // move of the shared write when a manifest appears mid-run, so the
    // operator meets the same exit-2 words the old CreateNew write had.
    // True means refused.
    private static async Task<bool> RefuseExistingManifestAsync(string manifestPath)
    {
        if (!File.Exists(manifestPath))
        {
            return false;
        }

        await Console.Error.WriteLineAsync($"sy11a-arch: {manifestPath} already exists; remove it before running init", CancellationToken.None).ConfigureAwait(false);
        return true;
    }

    // The line of a refused manifest write: the no-replace move's refusal
    // keeps the refuse-to-clobber wording, and every other refusal keeps
    // the shared write's own message.
    private static string ManifestRefusalLine(string manifestPath, TreeWriteRefusal refusal)
    {
        return refusal.Reason.StartsWith(TreeWriteMessages.ExistsReason, StringComparison.Ordinal)
            ? $"{manifestPath} already exists; remove it before running init"
            : $"could not write {manifestPath}: {refusal.Message}";
    }

    // The drafted manifest through the shared link-safe write (#880), in
    // its no-replace mode: the path is walked for links below the
    // repository root and the bytes land by a rename that refuses a
    // taken target, the way the old CreateNew write did.
    private static TreeWriteRefusal? WriteManifest(string path, string contents, string repositoryRoot)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(contents);
        return TreeReportFile.Write(path, repositoryRoot, stream => stream.Write(bytes, 0, bytes.Length), overwrite: false);
    }

    private sealed record TargetResolution(string TargetFullPath, int ExitCode);

    // The manifest's path, the repository root it lives in (the boundary of
    // the depth of inheritance) and the exit code of the resolution.
    private sealed record ManifestPathResolution(string ManifestPath, string RepositoryRoot, int ExitCode);
}