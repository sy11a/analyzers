using Sy11a.Gate;
using Sy11a.Gate.Workspace;

namespace Sy11a.Lint.Check;

// 0006 step 2 round msbuild (R-002) + T5 (ruling 2026-10-18): the
// msbuild evidence-source resolution and the binlog delete live in
// their own top-level type so CheckPipeline stays under the SYA0103
// coupling ceiling (case 0003 R-050, the same split MutateTargets /
// ProfileReportFinalizer do for their orchestrators): the merge of
// master's house rules and the msbuild mode put the orchestrator over
// the cap, and MsbuildEvidence / MsbuildEvidenceResult are referenced
// nowhere else in it.
internal static class BinlogEvidence
{
    // 0006 step 2 round msbuild (R-002): on a msbuild build, the binlog the
    // child wrote is the only evidence source; the replay reads it through
    // MsbuildEvidence.ReplayAsync (which delegates to Sy11a.Gate.MsbuildEvidence.
    // Replayer) and writes the same `build-evidence.json` record the dotnet
    // logger writes today. On a successful replay the produced record path
    // (replay.EvidenceRecordPath) replaces the default build-evidence.json;
    // a missing binlog (the build failed before msbuild could write one) is
    // also a SY-BUILDLOG: the run is incomplete. dotnet: the default path is
    // always the evidence source (no replay).
    //
    // 0006 step 2 T5 (ruling 2026-10-18): the binlog is gate-owned and is
    // deleted after the replay (success or failure). The BuildRunner
    // pre-existing-binlog refusal stays in BuildRunner; this method is the
    // symmetric post-replay step. A delete failure is swallowed: the binlog
    // is removed along with the run directory by the caller's runDir wipe
    // (CheckCommand.DeleteTempRoot / the profile check action) and
    // a permission race on the delete itself is not a run-level problem.
    internal static async Task<string> ResolveEvidenceRecordAsync(
        BuildTool buildTool,
        BuildResult build,
        string defaultRecordPath,
        string trustedDotnetPath,
        List<ToolProblem> evidenceProblems,
        string? sdkVersion,
        CancellationToken cancellationToken)
    {
        if (buildTool is not BuildTool.MsBuild)
        {
            return defaultRecordPath;
        }

        if (build.BinlogPath is null || !File.Exists(build.BinlogPath))
        {
            evidenceProblems.Add(new ToolProblem(
                MsbuildEvidence.ProblemId,
                $"msbuild build produced no binlog at '{build.BinlogPath ?? "(null)"}'; cannot verify what the build ran"));
            return defaultRecordPath;
        }

        try
        {
            MsbuildEvidence.MsbuildEvidenceResult replay = await MsbuildEvidence.ReplayAsync(
                build.BinlogPath, defaultRecordPath, trustedDotnetPath, sdkVersion, cancellationToken).ConfigureAwait(false);
            if (replay.IsSuccess)
            {
                return replay.EvidenceRecordPath ?? defaultRecordPath;
            }

            // Fail closed: a null Problem on a failed replay would silently drop the
            // SY-BUILDLOG; substitute a synthetic finding so the report always carries one.
            evidenceProblems.Add(replay.Problem ?? new ToolProblem(
                MsbuildEvidence.ProblemId,
                $"SY-BUILDLOG: replay failed without a problem (binlog at {build.BinlogPath})"));
            return defaultRecordPath;
        }
        finally
        {
            TryDeleteBinlog(build.BinlogPath);
        }
    }

    // The binlog is gate-owned and is removed after the replay. A delete
    // failure (the binlog locked, an OS-level I/O race) is not a run-level
    // problem and must not throw; the run directory wipe at the call site
    // covers the binlog path the same way.
    private static void TryDeleteBinlog(string binlogPath)
    {
        try
        {
            File.Delete(binlogPath);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
