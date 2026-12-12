using System.Diagnostics;
using Sy11a.Lint.Tests;

namespace Sy11a.Git.Tests;

/// <summary>
/// Packs a tool project of the repository with no build into a folder of the caller's, for the pack rows of the gates: the
/// pack does not rebuild the tool dll the CLI rows of the same run start. Linked into the other gates' large suites.
/// </summary>
internal static class ToolPackage
{
    /// <summary>
    /// Runs <c>dotnet pack &lt;projectDirectory&gt; -c &lt;configuration&gt; --no-build -o &lt;output&gt;</c>, asserts it
    /// succeeded, and answers the one <c>&lt;packageId&gt;.*.nupkg</c> it wrote. The caller builds the project directory
    /// from literals (<c>Path.Combine(RepositoryRoot.Find(), "src", "Sy11a.Git")</c>), so the path each test project
    /// reads is the one it declares in its Sy11aTestRepositoryReads item (SYA1004).
    /// </summary>
    public static async Task<string> PackAsync(string projectDirectory, string packageId, string configuration, string output, CancellationToken ct)
    {
        ProcessStartInfo startInfo = ChildProcess.DotnetStartInfo(
            RepositoryRoot.Find(),
            ["pack", projectDirectory, "-c", configuration, "--no-build", "-o", output]);
        ChildProcess.SetDotnetEnvironment(startInfo, environment: null);
        (int exitCode, string stdout, string stderr) = await ChildProcess.RunToEndAsync(
            startInfo,
            "dotnet pack " + projectDirectory,
            TierTimeout.CommandBound,
            ct);

        Assert.True(exitCode is 0, stdout + Environment.NewLine + stderr);
        return Assert.Single(Directory.GetFiles(output, packageId + ".*.nupkg", SearchOption.TopDirectoryOnly));
    }
}
