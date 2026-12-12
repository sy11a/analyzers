using System.Diagnostics;
using Sy11a.Lint.Tests;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The <c>git</c> a test fixture runs to build a repository: no user, system or inherited repository configuration, a fixed
/// identity, no signing. Nothing here touches the network.
/// </summary>
internal static class GitCli
{
    private static readonly string[] _identity =
    [
        "-c", "user.name=sy11a-test",
        "-c", "user.email=test@example.invalid",
        "-c", "commit.gpgsign=false",
    ];

    /// <summary>
    /// Runs <c>git</c> with the arguments in the directory, asserts exit 0 and returns what it printed.
    /// </summary>
    public static async Task<string> RunAsync(string workingDirectory, CancellationToken cancellationToken, params string[] arguments)
    {
        ProcessStartInfo startInfo = ChildProcess.StartInfo("git", workingDirectory, [.. _identity, .. arguments]);
        ClearInheritedGitVariables(startInfo);
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        string what = "git " + string.Join(' ', arguments);
        (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(startInfo, what, TierTimeout.CommandBound, cancellationToken);
        Assert.True(exitCode is 0, what + " failed: " + error);
        return output;
    }

    // The git a test runs builds a repository of its own, so the
    // inherited GIT_* variables of the machine go: they point a git at
    // another repository (GIT_DIR, GIT_INDEX_FILE), at another object
    // store (GIT_OBJECT_DIRECTORY), away from the objects it reads
    // (GIT_NO_REPLACE_OBJECTS) or away from the transport it needs
    // (GIT_ALLOW_PROTOCOL). The keys are collected first and removed
    // after: the dictionary is not edited while it is enumerated. The
    // gate's own environment — no transport, no replace refs — is for
    // the git a gate reads a repository with, not for the git a test
    // writes one.
    private static void ClearInheritedGitVariables(ProcessStartInfo startInfo)
    {
        List<string> inherited = [];
        foreach (string key in startInfo.Environment.Keys)
        {
            if (key.StartsWith("GIT_", StringComparison.Ordinal))
            {
                inherited.Add(key);
            }
        }

        foreach (string key in inherited)
        {
            _ = startInfo.Environment.Remove(key);
        }
    }
}
