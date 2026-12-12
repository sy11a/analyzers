using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// The project-graph read of a sy11a-test run (#1369 S4-2b) in the gate's
// tool load sandbox (TestSandboxStep): the `Sy11aTestListReferences` read
// executes repository targets, so before this it ran them on the host. On
// Linux it runs under the run's decision with the restore's NuGet pair
// (ToolLoadRun.PackagesEnvironment: an MSBuild SDK the restore fetched into
// the run folder is found), writes its facts into `<run>/graph` of its own
// run directory, and the host copies the regular files back into the
// run's graph directory and reads them there (ProjectGraphReader's
// hostGraphDirectory, ToolRunOutput.CopyBack): a link, a folder or another
// non-regular file the read left is SY-GRAPH. The run directory is deleted
// after the read. Every refusal - the run's decision, the run directory,
// the plan, a dotnet that is not fully qualified, a bwrap that did not
// start - is an AffectedException under SYT-PREFLIGHT (exit 2, never
// retried, never answered by a read on the host). Off the sandboxed
// platform the read runs unsandboxed into the graph directory and says so
// on stderr.
internal static class TestGraphRead
{
    private const string Step = "graph read";

    private const string RunDirectoryPrefix = "sy11a-test-graph-";

    private const string PreflightRuleId = "SYT-PREFLIGHT";

    public static async Task<ProjectGraph> ReadAsync(
        string target,
        string hostGraphDirectory,
        string targetsPath,
        string buildWorkingDirectory,
        TestSandboxDecision sandbox,
        string dotnetPath,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        if (await sandbox.PrepareAsync(cancellationToken).ConfigureAwait(false) is { } decisionRefusal)
        {
            throw Refused(decisionRefusal);
        }

        // Off the sandboxed platform the read runs on the host, straight
        // into the graph directory: no run directory is made (review minor 3).
        ToolLoadRequest request = TestSandboxStep.Request(sandbox, dotnetPath, buildWorkingDirectory, Step);
        if (TestSandboxStep.RunsUnsandboxed(request))
        {
            await Console.Error.WriteLineAsync(request.UnsandboxedPlatformLine, cancellationToken).ConfigureAwait(false);
            return await ProjectGraphReader.RunAsync(
                target, hostGraphDirectory, targetsPath, buildWorkingDirectory, dotnetPath, cancellationToken,
                targetName: TestGraphProtocol.ListReferencesTarget,
                runDirProperty: TestGraphProtocol.RunDirProperty).ConfigureAwait(false);
        }

        (DirectoryInfo? run, string? refusal) = await TestSandboxStep.OpenRunDirectoryAsync(sandbox, RunDirectoryPrefix, cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            throw Refused(refusal ?? "the run directory of the graph read was not created");
        }

        try
        {
            ToolLoadStart start = await ToolLoadRun.PlanAsync(request, run.FullName, cancellationToken).ConfigureAwait(false);
            BuildSandbox plan = start.Sandbox ?? throw new BuildSandboxException("the plan of the graph read carries no sandbox");

            // The targets file is named in the tool directory the plan binds
            // (review minor 2), not in the spelling the tool started from.
            return await ProjectGraphReader.RunAsync(
                target, Path.Combine(run.FullName, "graph"), TestSandboxStep.InToolDirectory(targetsPath, start.ToolDirectory), start.WorkingDirectory, dotnetPath, plan, cancellationToken,
                targetName: TestGraphProtocol.ListReferencesTarget,
                runDirProperty: TestGraphProtocol.RunDirProperty,
                environment: ToolLoadRun.PackagesEnvironment(sandbox.Packages),
                hostGraphDirectory: hostGraphDirectory).ConfigureAwait(false);
        }
        catch (BuildSandboxException ex)
        {
            throw new AffectedException(TestSandboxStep.RefusalPrefix(Step) + ex.Message, PreflightRuleId, ex);
        }
        finally
        {
            ToolRunDirectories.Delete(run);
        }
    }

    private static AffectedException Refused(string refusal) =>
        new(TestSandboxStep.RefusalPrefix(Step) + refusal, PreflightRuleId);
}
