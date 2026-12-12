using System.Text;

namespace Sy11a.Git.Tests;

/// <summary>
/// A stub <c>gh</c>: a small shell script that a test puts first on <c>PATH</c>, so that the real <c>gh</c> and the network
/// are never reached. Every call is appended to a log, so a test can see what the tool asked.
/// </summary>
internal sealed class StubGh
{
    // The separator that ends one call in the log (ASCII record separator): a call is the lines before it, one argument per
    // line, so an argument that holds a space or a quote stays one argument.
    private const char CallSeparator = '\u001e';

    private StubGh(string directory, string logPath, string environmentPath)
    {
        Directory = directory;
        LogPath = logPath;
        EnvironmentPath = environmentPath;
    }

    /// <summary>
    /// The file the script writes its environment to, one <c>KEY=VALUE</c> per line, overwritten by every call (#912).
    /// </summary>
    public string EnvironmentPath { get; }

    /// <summary>
    /// The environment the gh child of the last call actually received (empty when the stub was never called). A value that
    /// holds a newline would split over lines; no value a test plants does.
    /// </summary>
    public IReadOnlyDictionary<string, string> ReceivedEnvironment
    {
        get
        {
            Dictionary<string, string> received = [with(StringComparer.Ordinal)];
            if (!File.Exists(EnvironmentPath))
            {
                return received;
            }

            foreach (string line in File.ReadAllLines(EnvironmentPath))
            {
                int equals = line.IndexOf('=', StringComparison.Ordinal);
                if (equals > 0)
                {
                    received[line[..equals]] = line[(equals + 1)..];
                }
            }

            return received;
        }
    }

    /// <summary>
    /// The directory that holds the script; it goes first on <c>PATH</c>.
    /// </summary>
    public string Directory { get; }

    public string LogPath { get; }

    /// <summary>
    /// The stub's environment: <c>PATH</c> with the stub first.
    /// </summary>
    public IReadOnlyDictionary<string, string> Environment
    {
        get
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["PATH"] = Directory + Path.PathSeparator + System.Environment.GetEnvironmentVariable("PATH"),
            };
        }
    }

    /// <summary>
    /// A gh that answers <c>pr view</c> with a pull request whose base branch is <paramref name="baseRefName"/>.
    /// </summary>
    public static StubGh Answering(string directory, string baseRefName = "master")
    {
        string json = "{\"number\":7,\"title\":\"feat: stubbed\",\"body\":\"stubbed body\",\"baseRefName\":\"" + baseRefName
            + "\",\"headRefName\":\"feature/x\",\"state\":\"OPEN\"}";
        return Create(directory, "printf '%s' '" + json + "'\nexit 0");
    }

    /// <summary>
    /// A gh that says the pull request is not there.
    /// </summary>
    public static StubGh NotFound(string directory)
        => Create(directory, "echo 'GraphQL: Could not resolve to a PullRequest with the number of 99. HTTP 404: Not Found' >&2\nexit 1");

    /// <summary>
    /// A gh that cannot reach GitHub.
    /// </summary>
    public static StubGh Offline(string directory)
        => Create(directory, "echo 'error connecting to api.github.com: dial tcp: lookup api.github.com: no such host' >&2\nexit 1");

    /// <summary>
    /// A gh that is not logged in.
    /// </summary>
    public static StubGh Unauthenticated(string directory)
        => Create(directory, "echo 'To get started with GitHub CLI, please run:  gh auth login' >&2\nexit 4");

    /// <summary>
    /// A gh that prints <paramref name="output"/> (no single quote in it) and succeeds, whatever it is asked.
    /// </summary>
    public static StubGh Printing(string directory, string output)
        => Create(directory, "printf '%s' '" + output + "'\nexit 0");

    /// <summary>
    /// A gh that answers <c>pr view</c> with <paramref name="pullRequestJson"/> and <c>api</c> with <paramref name="apiOutput"/>
    /// (no single quote in either), and fails on anything else.
    /// </summary>
    public static StubGh Routing(string directory, string pullRequestJson, string apiOutput)
    {
        return Create(
            directory,
            "case \"$1\" in\n"
            + "  pr) printf '%s' '" + pullRequestJson + "'; exit 0 ;;\n"
            + "  api) printf '%s' '" + apiOutput + "'; exit 0 ;;\n"
            + "esac\n"
            + "echo 'unexpected call' >&2\nexit 1");
    }

    /// <summary>
    /// A gh that runs <paramref name="behaviour"/>, a shell script body, after it has logged its call.
    /// </summary>
    public static StubGh Scripted(string directory, string behaviour)
        => Create(directory, behaviour);

    /// <summary>
    /// The calls the stub received, each as its argument list.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>> Calls
    {
        get
        {
            if (!File.Exists(LogPath))
            {
                return [];
            }

            return
            [
                .. File.ReadAllText(LogPath)
                    .Split(CallSeparator, StringSplitOptions.RemoveEmptyEntries)
                    .Select(call => (IReadOnlyList<string>)SplitArguments(call))
                    .Where(arguments => arguments.Count > 0),
            ];
        }
    }

    // One argument per line, each line ended by a newline: dropping only the final empty segment keeps an empty-string argument.
    private static string[] SplitArguments(string call)
    {
        string[] segments = call.Split('\n');
        return segments[^1].Length is 0 ? segments[..^1] : segments;
    }

    private static StubGh Create(string directory, string behaviour)
    {
        _ = System.IO.Directory.CreateDirectory(directory);
        string logPath = Path.Combine(directory, "calls.log");
        string environmentPath = Path.Combine(directory, "environment.log");
        string script = new StringBuilder()
            .Append("#!/bin/sh\n")
            .Append("{ for argument in \"$@\"; do printf '%s\\n' \"$argument\"; done; printf '\\036'; } >> '").Append(logPath).Append("'\n")
            .Append("/usr/bin/env > '").Append(environmentPath).Append("'\n")
            .Append(behaviour).Append('\n')
            .ToString();
        string scriptPath = Path.Combine(directory, "gh");
        File.WriteAllText(scriptPath, script);
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("the stub gh is a shell script");
        }

        File.SetUnixFileMode(
            scriptPath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        return new StubGh(directory, logPath, environmentPath);
    }
}
