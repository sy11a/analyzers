using System.Globalization;
using System.Runtime.Versioning;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// A probe script run in the small tier's real bwrap sandbox (BubblewrapArguments) through either runner: TestProcessRunner
// with `/bin/sh` in place of dotnet and the script in place of the test dll, or StrykerRunner with `/bin/sh -c script`. The
// repository and the run folder lie under the test's temp directory. Shared by SmallTierSessionSandboxTests (#1479) and
// SmallTierHomeTmpfsTests (#1485).
[SupportedOSPlatform("linux")]
internal static class SmallTierProbe
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // Runs the probe as the small tier's test process ("test") or Stryker run ("stryker"); skips where the preflight finds
    // no usable trusted bwrap (a skip is not a pass), asserts that the probe exited 0, and returns its output.
    public static async Task<string> RunAsync(TempDirectory temp, string runner, string probe)
    {
        string repository = Directory.CreateDirectory(temp.Combine("repo")).FullName;
        string? problem = await PreflightChecks.BubblewrapProblemAsync(repository, Token);
        Assert.SkipUnless(problem is null, "this host has no usable trusted bwrap: " + problem);
        string script = "#!/bin/sh\n" + probe + "\nexit 0\n";

        (int exitCode, string output) = string.Equals(runner, "test", StringComparison.Ordinal)
            ? await RunAsTheTestProcessAsync(repository, script)
            : await RunAsTheStrykerRunAsync(temp, repository, script);

        Assert.True(exitCode is 0, "the " + runner + " probe exited " + exitCode.ToString(CultureInfo.InvariantCulture) + ": " + output);
        return output;
    }

    // The one line of the output that starts with the prefix, without it.
    public static string Verdict(string output, string prefix)
    {
        string line = Assert.Single(output.Split('\n'), candidate => candidate.StartsWith(prefix, StringComparison.Ordinal));
        return line[prefix.Length..].TrimEnd('\r');
    }

    // `/bin/sh` stands in for dotnet and the probe script for the test dll: the runner starts `/bin/sh <dll> <MTP arguments>`
    // in the sandbox, and the script ignores the arguments.
    private static async Task<(int ExitCode, string Output)> RunAsTheTestProcessAsync(string repository, string script)
    {
        Assert.True(TierLimits.TryGet("small", out TestTierLimit limit));
        string target = Path.Combine(Directory.CreateDirectory(Path.Combine(repository, "bin")).FullName, "Probe.Tests.dll");
        await File.WriteAllTextAsync(target, script, Token);
        TestRunRequest request = new("/bin/sh", target, Path.Combine(repository, "results"), repository, "Probe.Tests", limit, "Probe.Tests.trx", []);
        TestRunResult result = await TestProcessRunner.RunAsync(request, Token);
        return (result.ExitCode, result.Output);
    }

    private static async Task<(int ExitCode, string Output)> RunAsTheStrykerRunAsync(TempDirectory temp, string repository, string script)
    {
        string runDirectory = Directory.CreateDirectory(temp.Combine("run")).FullName;
        StrykerRunRequest request = new("/bin/sh", "/usr", ["-c", script], runDirectory, repository, repository, "small", NuGetPackagesDirectory: null);
        StrykerRunResult result = await StrykerRunner.RunAsync(request, hardTimeout: TimeSpan.FromMinutes(2), Token);
        return (result.ExitCode, result.Output);
    }
}
