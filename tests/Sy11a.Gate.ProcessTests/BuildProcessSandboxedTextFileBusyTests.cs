using System.Globalization;
using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// ETXTBSY inside the sandbox (#1222): bwrap starts, but its execvp of a dotnet that a forked child still holds open for
/// writing fails, and the run answers bwrap's exit 1 with the one line "bwrap: execvp &lt;dotnet&gt;: Text file busy". The
/// sandboxed build retries exactly that answer on ProcessStartRetry's bound (5 attempts), each attempt a fresh start of bwrap;
/// any other answer is the result as it came. The bwrap is a fake at a full path that counts its starts in a file and answers
/// the busy line for its first <c>n</c> starts, so no timer and no real busy file decide a row. Unix only.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class BuildProcessSandboxedTextFileBusyTests : IDisposable
{
    private readonly string _directory = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-sandbox-busy-").FullName);

    private string Dotnet => Path.Combine(_directory, "dotnet");

    private string Counter => Path.Combine(_directory, "starts");

    private string BusyLine => "bwrap: execvp " + Dotnet + ": Text file busy";

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    // A bwrap that ignores its arguments and, for its first `failures` starts, prints `failure` to stderr and exits 1; every
    // later start prints "built" and exits 0.
    private string PlantBwrap(int failures, string failure)
    {
        string path = Path.Combine(_directory, "bwrap");
        File.WriteAllText(
            path,
            "#!/bin/sh\n"
            + "n=$(cat '" + Counter + "' 2>/dev/null || echo 0)\n"
            + "n=$((n + 1))\n"
            + "echo $n > '" + Counter + "'\n"
            + "if [ $n -le " + failures.ToString(CultureInfo.InvariantCulture) + " ]; then\n"
            + "  printf '%s\\n' '" + failure + "' >&2\n"
            + "  exit 1\n"
            + "fi\n"
            + "echo built\n"
            + "exit 0\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    // The fixture folder is the working directory and bound writable: a working directory under the tmpfs over /tmp needs a
    // bind of the plan (#1473).
    private async Task<(BuildProcessResult Result, int Starts)> RunAsync(int failures, string failure)
    {
        string bwrap = PlantBwrap(failures, failure);
        BuildProcessResult result = await BuildProcess.RunAsync(
            Dotnet,
            ["build"],
            _directory,
            environment: null,
            new BuildSandbox([], [_directory], bwrap),
            TestContext.Current.CancellationToken);
        string count = await File.ReadAllTextAsync(Counter, TestContext.Current.CancellationToken);
        return (result, int.Parse(count.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task TwoBusyExecs_AreRetriedAndTheThirdRunIsTheResultAsync()
    {
        (BuildProcessResult result, int starts) = await RunAsync(failures: 2, BusyLine);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("built", result.Output, StringComparison.Ordinal);
        Assert.Equal(3, starts);
    }

    [Fact]
    public async Task MoreBusyExecsThanTheBound_StopAtFiveStartsWithTheLastAnswerAsync()
    {
        (BuildProcessResult result, int starts) = await RunAsync(failures: 100, BusyLine);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(BusyLine, result.Output.Trim());
        Assert.Equal(5, starts);
    }

    // Regression guard: another execvp failure of bwrap is not retried.
    [Fact]
    public async Task AnotherExecFailure_IsNotRetriedAsync()
    {
        (BuildProcessResult result, int starts) = await RunAsync(failures: 100, "bwrap: execvp " + Dotnet + ": No such file or directory");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(1, starts);
    }

    // Regression guard: the busy words among other output are a run that did something, not bwrap's own answer.
    [Fact]
    public async Task TheBusyLineAmongOtherOutput_IsNotRetriedAsync()
    {
        (BuildProcessResult result, int starts) = await RunAsync(failures: 100, "restoring'\nprintf '%s\\n' '" + BusyLine);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("restoring", result.Output, StringComparison.Ordinal);
        Assert.Equal(1, starts);
    }
}
