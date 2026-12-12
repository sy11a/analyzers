using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The git the runner starts carries the shared gate environment (#893): no lazy fetch, no replace objects, no prompt, no
/// protocol allowed and <c>-c protocol.allow=never</c> ahead of everything else, whatever the caller inherited. Seen through a
/// stand-in <c>git</c> outside the repository that prints its environment and its arguments. The test changes the
/// <c>PATH</c> and the environment of this process, so it shares the collection that nothing runs beside. POSIX shell only.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class GitRunnerEnvironmentTests
{
    private static readonly string[] _inherited =
    [
        "PATH", "GIT_NO_LAZY_FETCH", "GIT_NO_REPLACE_OBJECTS", "GIT_TERMINAL_PROMPT", "GIT_ALLOW_PROTOCOL", "GIT_PROTOCOL_FROM_USER",
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_started_git_has_the_gate_environment_and_the_protocol_pair_firstAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in git is a POSIX shell script");
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string bin = Path.Combine(repository.SideDirectory, "bin");
        _ = Directory.CreateDirectory(bin);
        string git = Path.Combine(bin, "git");
        await File.WriteAllTextAsync(git, "#!/bin/sh\n/usr/bin/env\nprintf 'ARG=%s\\n' \"$@\"\n", Token);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(git, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Dictionary<string, string?> saved = _inherited.ToDictionary(name => name, name => Environment.GetEnvironmentVariable(name), StringComparer.Ordinal);
        GitResult result;
        try
        {
            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + saved["PATH"]);
            OwnershipReadSeam.SetRootOwned();
            Environment.SetEnvironmentVariable("GIT_NO_LAZY_FETCH", "0");
            Environment.SetEnvironmentVariable("GIT_NO_REPLACE_OBJECTS", "0");
            Environment.SetEnvironmentVariable("GIT_TERMINAL_PROMPT", "1");
            Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", "file:ext");
            Environment.SetEnvironmentVariable("GIT_PROTOCOL_FROM_USER", "1");

            result = await GitRunner.RunAsync(repository.WorkDirectory, ["rev-parse", "--show-toplevel"], allowFetch: false, deadline: null, Token);
        }
        finally
        {
            OwnershipReadSeam.Reset();
            foreach (KeyValuePair<string, string?> variable in saved)
            {
                Environment.SetEnvironmentVariable(variable.Key, variable.Value);
            }
        }

        Assert.True(result.ExitCode is 0, result.StandardError);
        string[] lines = result.StandardOutput.Split('\n');
        Assert.Contains("GIT_NO_LAZY_FETCH=1", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_NO_REPLACE_OBJECTS=1", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_TERMINAL_PROMPT=0", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_ALLOW_PROTOCOL=", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_PROTOCOL_FROM_USER=0", lines, StringComparer.Ordinal);
        string[] arguments = [.. lines.Where(line => line.StartsWith("ARG=", StringComparison.Ordinal)).Select(line => line["ARG=".Length..])];
        Assert.Equal(["rev-parse", "--show-toplevel"], arguments[^2..], StringComparer.Ordinal);
        int pair = Array.IndexOf(arguments, "protocol.allow=never");
        Assert.True(pair > 0 && arguments[pair - 1] is "-c", string.Join(' ', arguments));
        Assert.All(arguments[..pair], argument => Assert.True(argument is "-c" || argument.Contains('=', StringComparison.Ordinal), argument));
    }

    // The one legitimate consumer of a GIT_ word after the strip (#952): the runner sets GIT_CONFIG_NOSYSTEM and
    // GIT_OPTIONAL_LOCKS after Apply, so they reach the child, while an inherited config injection, BASH_ENV and LD_PRELOAD do not.
    [Fact]
    public async Task The_runners_no_system_config_pin_reaches_the_child_and_an_inherited_injection_does_notAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in git is a POSIX shell script");
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string bin = Path.Combine(repository.SideDirectory, "bin");
        _ = Directory.CreateDirectory(bin);
        string git = Path.Combine(bin, "git");
        await File.WriteAllTextAsync(git, "#!/bin/sh\n/usr/bin/env\n", Token);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(git, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        string[] stripped = ["GIT_CONFIG_COUNT", "GIT_CONFIG_KEY_0", "GIT_CONFIG_VALUE_0", "GIT_CONFIG_PARAMETERS", "BASH_ENV", "LD_PRELOAD"];
        string[] names = ["PATH", "GIT_CONFIG_NOSYSTEM", "GIT_OPTIONAL_LOCKS", .. stripped];
        Dictionary<string, string?> saved = names.ToDictionary(name => name, name => Environment.GetEnvironmentVariable(name), StringComparer.Ordinal);
        GitResult result;
        try
        {
            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + saved["PATH"]);
            OwnershipReadSeam.SetRootOwned();
            Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "0");
            Environment.SetEnvironmentVariable("GIT_OPTIONAL_LOCKS", "1");
            foreach (string name in stripped)
            {
                Environment.SetEnvironmentVariable(name, "/checkout/hostile");
            }

            result = await GitRunner.RunAsync(repository.WorkDirectory, ["rev-parse", "--show-toplevel"], allowFetch: false, deadline: null, Token);
        }
        finally
        {
            OwnershipReadSeam.Reset();
            foreach (KeyValuePair<string, string?> variable in saved)
            {
                Environment.SetEnvironmentVariable(variable.Key, variable.Value);
            }
        }

        Assert.True(result.ExitCode is 0, result.StandardError);
        string[] lines = result.StandardOutput.Split('\n');
        Assert.Contains("GIT_CONFIG_NOSYSTEM=1", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_OPTIONAL_LOCKS=0", lines, StringComparer.Ordinal);
        Assert.All(stripped, name => Assert.DoesNotContain(lines, line => line.StartsWith(name + "=", StringComparison.Ordinal)));
    }
}
