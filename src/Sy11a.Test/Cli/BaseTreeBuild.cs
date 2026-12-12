using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The build of one test project in the vacuity base tree (#1120, R-103): restore, then build with the properties
// that keep the head's test code from failing for reasons that say nothing about vacuity. The base build is
// checked by the base analyzers and the style rules otherwise (the in-tree policy loads into the test projects
// and warnings are errors), so self-policy, warnings-as-errors and code-style-in-build are off. There is no
// build logger: the evidence of this tree is never read. "Built" means exit 0 and no error line of any prefix.
internal static class BaseTreeBuild
{
    public static async Task<BaseBuildResult> BuildAsync(
        string projectPath,
        string treeRoot,
        string dotnetPath,
        CancellationToken cancellationToken)
    {
        // #1369 S4-3: the vacuity base tree still restores and builds on the host; residual until S4-3.
        BuildResult restore = await TestBuild.HostRestoreAsync(projectPath, treeRoot, dotnetPath, cancellationToken).ConfigureAwait(false);
        if (restore.ExitCode is not 0)
        {
            return BaseBuildResult.Of(restore.ExitCode, restore.Output);
        }

        // #1369 S4-3: the vacuity base tree still restores and builds on the host; residual until S4-3.
        BuildProcessResult build = await BuildProcess.RunAsync(
            dotnetPath, BuildArguments(projectPath), treeRoot, environment: null, sandbox: null, cancellationToken).ConfigureAwait(false);
        return BaseBuildResult.Of(build.ExitCode, build.Output);
    }

    internal static string[] BuildArguments(string projectPath)
    {
        return
        [
            "build",
            Path.GetFullPath(projectPath),
            "-p:Sy11aSelfPolicy=false",
            "-p:TreatWarningsAsErrors=false",
            "-p:EnforceCodeStyleInBuild=false",
            "-p:UseMicrosoftTestingPlatformRunner=true",
            "-nologo",
            "-noAutoResponse",
            "-nodeReuse:false",
        ];
    }
}
