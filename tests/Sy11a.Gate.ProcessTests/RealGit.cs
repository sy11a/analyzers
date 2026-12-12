using System.Diagnostics;
using System.Text;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The real <c>git</c> a test runs to build a repository: no user, system or inherited repository configuration, a fixed
/// identity, no signing, no network. Callers run on the PATH of the test process.
/// </summary>
internal static class RealGit
{
    /// <summary>
    /// Runs git in the directory with the arguments, asserts exit 0 and returns its standard output.
    /// </summary>
    public static async Task<string> RunAsync(string workingDirectory, CancellationToken cancellationToken, params string[] arguments)
    {
        (int exitCode, string output, string error) = await TryRunAsync(workingDirectory, environment: null, cancellationToken, arguments);
        Assert.True(exitCode is 0, "git " + string.Join(' ', arguments) + " failed: " + error);
        return output;
    }

    /// <summary>
    /// Runs git in the directory with the arguments (and the given environment variables on top) and returns the exit code,
    /// standard output and standard error, whatever the exit code is.
    /// </summary>
    public static async Task<(int ExitCode, string Output, string Error)> TryRunAsync(
        string workingDirectory,
        IReadOnlyDictionary<string, string>? environment,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        ProcessStartInfo startInfo = new("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
        };
        string[] all = ["-c", "user.name=sy11a-test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", .. arguments];
        foreach (string argument in all)
        {
            startInfo.ArgumentList.Add(argument);
        }

        ClearInheritedGitVariables(startInfo);
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        foreach ((string name, string value) in environment ?? new Dictionary<string, string>(StringComparer.Ordinal))
        {
            startInfo.Environment[name] = value;
        }

        using Process process = new() { StartInfo = startInfo };
        _ = process.Start();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return (process.ExitCode, await stdout, await stderr);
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

    /// <summary>
    /// A new repository of one directory under the base.
    /// </summary>
    public static async Task<string> InitAsync(string baseDirectory, string name, CancellationToken cancellationToken)
    {
        string repository = Path.Combine(baseDirectory, name);
        _ = Directory.CreateDirectory(repository);
        _ = await RunAsync(repository, cancellationToken, "init", "--quiet");
        return repository;
    }

    /// <summary>
    /// Writes a file under the repository, creating its directories.
    /// </summary>
    public static void Write(string repository, string path, string text)
        => WriteBytes(repository, path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text));

    public static void WriteBytes(string repository, string path, byte[] bytes)
    {
        string full = Path.Combine(repository, path);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    /// <summary>
    /// Stages everything and commits it; the object id of the new commit.
    /// </summary>
    public static async Task<string> CommitAllAsync(string repository, CancellationToken cancellationToken, string message = "change")
    {
        _ = await RunAsync(repository, cancellationToken, "add", "-A");
        _ = await RunAsync(repository, cancellationToken, "commit", "--quiet", "--allow-empty", "-m", message);
        return (await RunAsync(repository, cancellationToken, "rev-parse", "HEAD")).Trim();
    }

    /// <summary>
    /// The object id of a name in the repository, as <c>git rev-parse</c> prints it.
    /// </summary>
    public static async Task<string> ParseAsync(string repository, string name, CancellationToken cancellationToken)
        => (await RunAsync(repository, cancellationToken, "rev-parse", name)).Trim();
}
