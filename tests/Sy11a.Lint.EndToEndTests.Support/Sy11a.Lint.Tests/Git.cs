using System.Diagnostics;
using System.Globalization;

namespace Sy11a.Lint.Tests;

/// <summary>
/// Runs git in a temporary repository.
/// </summary>
public static class Git
{
    public static async Task InitAsync(string directory)
    {
        _ = Directory.CreateDirectory(directory);
        _ = await RunAsync(directory, "init", "-q", "-b", "master");
        _ = await RunAsync(directory, "config", "user.name", "Test");
        _ = await RunAsync(directory, "config", "user.email", "test@example.test");
        _ = await RunAsync(directory, "config", "commit.gpgsign", "false");
    }

    /// <summary>
    /// Points origin/HEAD at origin/master, the way a clone does, without a remote.
    /// </summary>
    public static async Task SetOriginHeadAsync(string directory)
    {
        _ = await RunAsync(directory, "update-ref", "refs/remotes/origin/master", "refs/heads/master");
        _ = await RunAsync(directory, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/master");
    }

    public static async Task<string> RunAsync(string directory, params string[] arguments)
    {
        ProcessStartInfo startInfo = new("git")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            Environment =
            {
                ["GIT_CONFIG_NOSYSTEM"] = "1",
                ["GIT_CONFIG_GLOBAL"] = Path.Combine(directory, ".no-global-gitconfig"),
            },
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        string output = await stdout;
        string errors = await stderr;
        Assert.True(
            process.ExitCode is 0,
            string.Create(CultureInfo.InvariantCulture, $"git {string.Join(' ', arguments)} failed ({process.ExitCode}): {errors}"));
        return output.Trim();
    }
}
