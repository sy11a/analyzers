using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// #1369 S4-2b rows 4 and 5: what the gate's tool load sandbox keeps a build step's code from doing to the run, end to end
// through the stand-in `dotnet` of FakeDotnetBuild: planting a record for the next step in the run's temp root, and leaving
// a process running after the step. The rows skip on a host without a trusted, working bwrap, setpriv, unshare and pasta.
[SupportedOSPlatform("linux")]
public sealed class BuildStepIsolationProcessTests : IDisposable
{
    private readonly FakeDotnetBuild _build = new();

    public void Dispose() => _build.Dispose();

    // Polls /proc (reads only) every 100 ms until no process holds `marker` as an argument or `within` has passed; answers
    // whether none is left.
    private static async Task<bool> GoneWithinAsync(string marker, TimeSpan within)
    {
        long start = TimeProvider.System.GetTimestamp();
        while (TimeProvider.System.GetElapsedTime(start) < within)
        {
            if (BuildSandboxProcessTests.ProcessesWithArgument(marker).Count is 0)
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), TimeProvider.System, TestContext.Current.CancellationToken);
        }

        return BuildSandboxProcessTests.ProcessesWithArgument(marker).Count is 0;
    }

    // #1369 S4-2b row 4, the evidence plant (F4): step 1 of a forced set (the incremental build, the repository's code) copies
    // a forged record - a Csc of the forced project - to the temp root's path of step 2's record, and step 2 (the forced
    // rebuild) leaves no record of its own. The plant ran (one line in its log), but the forged record is never read: no
    // sandbox binds the temp root, so the copy cannot reach the host's folder, and step 2's copy-back resets the temp root's
    // build folder anyway. The result is a clean run's with the same records: step 2's missing record is SY-BUILDLOG, and the
    // index holds nothing, not the forged Csc. Vacuity: on 9033bcc4f the steps ran on the host, the plant landed at step 2's record path, and the
    // run indexed the forged Csc with no problem.
    [Fact]
    public async Task A_record_a_build_step_plants_for_the_next_step_is_never_read_and_the_result_is_a_clean_runsAsync()
    {
        ForcedCscSet forced = _build.ForcedSetOf("Changed");
        string changed = _build.ProjectPath("Changed");
        _build.PlantRecord(1);
        _build.Plant("forge", 1, JsonSerializer.Serialize(FakeDotnetBuild.RecordOf(changed), BuildEvidence.SerializerOptions));

        (BuildSelectionResult result, string[] calls) = await _build.BuildAsync([_build.ProjectPath("Selected.Tests")], forced);

        Assert.Equal(2, calls.Length);
        _ = Assert.Single(await File.ReadAllLinesAsync(Path.Combine(_build.Plants, "forge.log"), TestContext.Current.CancellationToken));
        _ = FakeDotnetBuild.SingleBuildLogProblem(result);
        Assert.False(result.Evidence.TryGet(changed, out _), "the forged Csc record was read");
    }

    // #1369 S4-2b row 5: a process the build leaves behind (`setsid sleep <unique>` in the background, its output closed, so
    // the step itself exits at once) is gone within a few seconds of the step's end: the sandbox's PID namespace and
    // --die-with-parent take it along. Leftovers are killed whatever the outcome. Vacuity: on 9033bcc4f the step ran on the
    // host and the new session's sleep outlived it.
    [Fact]
    public async Task A_process_the_build_leaves_behind_is_gone_after_the_stepAsync()
    {
        string marker = "6000." + RandomNumberGenerator.GetInt32(1, int.MaxValue).ToString(CultureInfo.InvariantCulture);
        _build.PlantRecord(1, _build.ProjectPath("App"));
        _build.Plant("linger", 1, marker);
        try
        {
            (BuildSelectionResult result, _) = await _build.BuildAsync(perProjectTargets: null, forced: null);

            Assert.Null(result.FailedBuild);
            Assert.True(
                await GoneWithinAsync(marker, TimeSpan.FromSeconds(5)),
                "the build left a process behind: " + BuildSandboxProcessTests.Describe(BuildSandboxProcessTests.ProcessesWithArgument(marker)));
        }
        finally
        {
            foreach ((int pid, _) in BuildSandboxProcessTests.ProcessesWithArgument(marker))
            {
                BuildSandboxProcessTests.KillQuietly(pid);
            }
        }
    }
}
