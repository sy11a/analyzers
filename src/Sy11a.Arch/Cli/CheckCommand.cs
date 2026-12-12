using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Cli;

internal static class CheckCommand
{
    public static async Task<int> RunAsync(
        string? target,
        string? output,
        bool affected,
        string? baseRefOverride,
        CancellationToken cancellationToken)
    {
        if (await CliTargetRoot.ResolveEntryAsync(target, "sy11a-arch", Console.Error).ConfigureAwait(false) is not { } entry)
        {
            return 2;
        }

        string outputFullPath = CheckReportWriter.Writer.ResolveOutputPath(output, entry.RepositoryRoot);

        // #1368 C8: the workspace load, the coupling log and (in the two runs) the rule
        // passes, the clones, the report sections and the report write are each a
        // `phase:` line on stderr (report only).
        LoadOutcome.Ok? ok = await PhaseTiming.TimeAsync(
            "workspace",
            async () => await CheckSolutionLoader.LoadAsync(entry.TargetFullPath, entry.WorkingDirectory, outputFullPath, entry.RepositoryRoot, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        if (ok is null)
        {
            return 2;
        }

        IProjectEvaluation referenceReader = ok.Solution.Evaluation;
        ProjectGraph? graph = CheckProjectGraphBuilder.TryBuild(ok, referenceReader, outputFullPath, entry.RepositoryRoot);
        if (graph is null)
        {
            return 2;
        }

        int? policyExit = CheckPolicyRunner.Run(ok, referenceReader, affected, outputFullPath, entry.RepositoryRoot);
        if (policyExit is { } code)
        {
            return code;
        }

        // The install step (S-4): the pinned jscpd binary is installed before any rule
        // pass runs. A failure is the SY-JSCPD tool problem the SARIF report carries;
        // the report is written here, after the install await, and the run exits 2.
        JscpdInstallResult installResult = await JscpdInstaller.EnsureInstalledAsync(JscpdPolicy.ResolvePlatform(), cancellationToken).ConfigureAwait(false);
        if (!installResult.Succeeded)
        {
            _ = CheckReportWriter.Writer.WriteAndReport(
                JscpdPass.JscpdToolFailureReport(installResult.FailureMessage ?? "jscpd is not installed", affected ? "affected" : "full"),
                outputFullPath,
                entry.RepositoryRoot);
            return 2;
        }

        string couplingLogText = await PhaseTiming.TimeAsync(
            "coupling",
            async () => await CheckCouplingLog.FetchAsync(entry.RepositoryRoot, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        return affected
            ? await CheckAffectedRun.RunAsync(ok, graph, referenceReader, baseRefOverride, entry.RepositoryRoot, outputFullPath, couplingLogText, installResult.Platform!, installResult.ExecutablePath, cancellationToken).ConfigureAwait(false)
            : await CheckFullRun.RunAsync(ok, graph, referenceReader, entry.RepositoryRoot, outputFullPath, couplingLogText, installResult.Platform!, installResult.ExecutablePath, cancellationToken).ConfigureAwait(false);
    }
}
