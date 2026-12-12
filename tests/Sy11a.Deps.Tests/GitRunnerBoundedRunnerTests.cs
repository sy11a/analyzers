using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The runner's git is started by the gate's bounded runner (N13 slice A, #1222): the runner keeps its own words
/// (the forced <c>-c core.fsmonitor=false</c> pair, the optional-locks and no-system-config environment), the fetch
/// entry keeps the https-only transport and does not carry <c>-c protocol.allow=never</c>, and a run the bounded
/// runner refuses is an answer (<c>-1</c> and the reason), not an exception. Seen through a stand-in <c>git</c> on the
/// <c>PATH</c>; the test changes the <c>PATH</c> of this process, so it shares the collection that nothing runs beside.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class GitRunnerBoundedRunnerTests
{
    private static readonly string[] _fetchArguments = ["ls-remote", "--symref", "origin", "HEAD"];

    private static readonly string[] _localArguments = ["rev-parse", "--show-toplevel"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<GitResult> RunAsync(string script, bool rootOwned, Func<string, CancellationToken, Task<GitResult>> run)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in git is a POSIX shell script");
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string bin = Path.Combine(repository.SideDirectory, "bin");
        _ = Directory.CreateDirectory(bin);
        string git = Path.Combine(bin, "git");
        await File.WriteAllTextAsync(git, script, Token);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(git, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        string? savedPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + savedPath);
            if (rootOwned)
            {
                OwnershipReadSeam.SetRootOwned();
            }

            return await run(repository.WorkDirectory, Token);
        }
        finally
        {
            OwnershipReadSeam.Reset();
            Environment.SetEnvironmentVariable("PATH", savedPath);
        }
    }

    private static string[] Arguments(GitResult result)
        => [.. result.StandardOutput.Split('\n').Where(line => line.StartsWith("ARG=", StringComparison.Ordinal)).Select(line => line["ARG=".Length..])];

    private const string PrintEnvironmentAndArguments = "#!/bin/sh\n/usr/bin/env\nprintf 'ARG=%s\\n' \"$@\"\n";

    [Fact]
    public async Task A_local_read_keeps_the_forced_fsmonitor_pair_ahead_of_the_subcommand_and_the_lock_and_config_pinsAsync()
    {
        GitResult result = await RunAsync(PrintEnvironmentAndArguments, rootOwned: true, async (directory, token) => await GitRunner.RunAsync(directory, _localArguments, allowFetch: false, deadline: null, token));

        Assert.True(result.ExitCode is 0, result.StandardError);
        string[] arguments = Arguments(result);
        int pair = Array.FindIndex(arguments, argument => string.Equals(argument, "core.fsmonitor=false", StringComparison.Ordinal));
        Assert.True(pair > 0 && arguments[pair - 1] is "-c", string.Join(' ', arguments));
        Assert.True(pair < Array.FindIndex(arguments, argument => string.Equals(argument, "rev-parse", StringComparison.Ordinal)), string.Join(' ', arguments));
        Assert.Contains("protocol.allow=never", arguments, StringComparer.Ordinal);
        string[] lines = result.StandardOutput.Split('\n');
        Assert.Contains("GIT_OPTIONAL_LOCKS=0", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_CONFIG_NOSYSTEM=1", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_ALLOW_PROTOCOL=", lines, StringComparer.Ordinal);
    }

    [Fact]
    public async Task The_fetch_entry_keeps_https_the_fsmonitor_pair_and_the_pins_but_not_the_protocol_denyAsync()
    {
        GitResult result = await RunAsync(
            PrintEnvironmentAndArguments, rootOwned: true, async (directory, token) => await GitRunner.RunAsync(directory, _fetchArguments, allowFetch: true, TimeSpan.FromSeconds(30), token));

        Assert.True(result.ExitCode is 0, result.StandardError);
        string[] arguments = Arguments(result);
        string[] lines = result.StandardOutput.Split('\n');
        Assert.Contains("GIT_ALLOW_PROTOCOL=https", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_OPTIONAL_LOCKS=0", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_CONFIG_NOSYSTEM=1", lines, StringComparer.Ordinal);
        Assert.DoesNotContain("protocol.allow=never", arguments, StringComparer.Ordinal);
        int pair = Array.FindIndex(arguments, argument => string.Equals(argument, "core.fsmonitor=false", StringComparison.Ordinal));
        Assert.True(pair > 0 && arguments[pair - 1] is "-c", string.Join(' ', arguments));
        Assert.Equal(_fetchArguments, arguments[^_fetchArguments.Length..], StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_stdout_past_the_cap_is_a_refusal_answer_not_the_output_and_not_an_exceptionAsync()
    {
        GitResult result = await RunAsync(
            "#!/bin/sh\nPATH=/usr/bin:/bin:/usr/sbin\nexport PATH\nhead -c 200000 /dev/zero | tr '\\0' w\n", rootOwned: true, async (directory, token) => await GitRunner.RunAsync(directory, _localArguments, allowFetch: false, deadline: null, token));

        Assert.Equal(-1, result.ExitCode);
        Assert.Equal(string.Empty, result.StandardOutput);
        Assert.Contains("output larger than 65536 bytes", result.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fetch_past_its_deadline_is_a_timed_out_answerAsync()
    {
        GitResult result = await RunAsync(
            "#!/bin/sh\nPATH=/usr/bin:/bin:/usr/sbin\nexport PATH\nexec sleep 60\n", rootOwned: true, async (directory, token) => await GitRunner.RunAsync(directory, _fetchArguments, allowFetch: true, TimeSpan.FromSeconds(1), token));

        Assert.Equal(-1, result.ExitCode);
        Assert.Contains("timed out", result.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_git_the_gate_does_not_trust_is_not_started_and_the_answer_carries_the_refusalAsync()
    {
        GitResult result = await RunAsync(
            "#!/bin/sh\necho started\n", rootOwned: false, async (directory, token) => await GitRunner.RunAsync(directory, _localArguments, allowFetch: false, deadline: null, token));

        Assert.Equal(-1, result.ExitCode);
        Assert.DoesNotContain("started", result.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("could not start git", result.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failing_git_keeps_its_exit_code_and_its_standard_errorAsync()
    {
        GitResult result = await RunAsync(
            "#!/bin/sh\nPATH=/usr/bin:/bin:/usr/sbin\nexport PATH\necho boom >&2\nexit 7\n", rootOwned: true, async (directory, token) => await GitRunner.RunAsync(directory, _localArguments, allowFetch: false, deadline: null, token));

        Assert.Equal(7, result.ExitCode);
        Assert.Contains("boom", result.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failing_git_reports_its_standard_error_escaped_so_it_cannot_forge_a_line_of_the_reasonAsync()
    {
        GitResult result = await RunAsync(
            "#!/bin/sh\nPATH=/usr/bin:/bin:/usr/sbin\nexport PATH\nprintf 'bad\\001tick`slash\\\\lit\\\\u000A\\nforged: line\\n' >&2\nexit 128\n",
            rootOwned: true,
            async (directory, token) => await GitRunner.RunAsync(directory, _fetchArguments, allowFetch: true, TimeSpan.FromSeconds(30), token));

        Assert.Equal(128, result.ExitCode);
        Assert.Equal(@"bad\u0001tick\u0060slash\\lit\\u000A\u000Aforged: line", result.StandardError);
    }
}
