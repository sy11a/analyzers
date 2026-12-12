using System.Diagnostics;
using System.Globalization;
using Sy11a.Lint.Tests;

namespace Sy11a.Test.EndToEndTests;

/// <summary>
/// Runs the real sy11a-test process (its built dll, with `dotnet`, as the lint harness does for sy11a-lint).
/// </summary>
internal static class GateToolHarness
{
    private static readonly TimeSpan _runTimeout = TierTimeout.CommandBound;

    public static async Task<CheckRun> RunAsync(GateRun run)
    {
        (string commandLine, int exitCode, string output, string error) = await ChildProcess.RunToolAsync(
            run.WorkingDirectory,
            Path.Combine(ToolLocation.Directory, "Sy11a.Test.dll"),
            run.Arguments,
            run.Environment,
            _runTimeout,
            TestContext.Current.CancellationToken);
        return new CheckRun(commandLine, exitCode, output, error, run.ReportPath);
    }

    /// <summary>
    /// `dotnet restore` of the repository once, so every later run reads a restored project graph (the packages' props,
    /// such as xunit.v3's IsTestProject, only exist after a restore).
    /// </summary>
    public static async Task RestoreAsync(string workingDirectory, IReadOnlyDictionary<string, string> environment)
    {
        ProcessStartInfo startInfo = ChildProcess.DotnetStartInfo(workingDirectory, ["restore"]);
        ChildProcess.SetDotnetEnvironment(startInfo, environment);
        (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(startInfo, "dotnet restore", _runTimeout, TestContext.Current.CancellationToken);
        Assert.True(exitCode is 0, "dotnet restore failed:" + Environment.NewLine + output + error);
    }

    /// <summary>
    /// Medium and large tests need Docker (the tool's preflight runs `docker info`): fail with a clear message, never skip.
    /// </summary>
    public static async Task RequireDockerAsync()
    {
        ProcessStartInfo startInfo = new("docker", "info")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        try
        {
            (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(startInfo, "docker info", _runTimeout, TestContext.Current.CancellationToken);
            if (exitCode is not 0)
            {
                Assert.Fail("Docker is required for the medium and large tiers of this test, but `docker info` exited "
                    + exitCode.ToString(CultureInfo.InvariantCulture) + ": start the Docker daemon or set DOCKER_HOST." + Environment.NewLine + output + error);
            }
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Assert.Fail("Docker is required for the medium and large tiers of this test, but `docker` could not be started: " + ex.Message);
        }
    }

    public static string FindRepositoryRoot() => RepositoryRoot.Find();

    public static void CopyDirectory(string source, string destination) => TestDirectories.Copy(source, destination);
}
