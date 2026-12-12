using System.ComponentModel;
using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// A start that fails with ETXTBSY (errno 26: a just-written executable that a forked child still holds open for writing) is
/// retried a bounded number of times; any other error, and the last ETXTBSY, is the could-not-start result.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class BuildProcessTextFileBusyTests
{
    private const int TextFileBusy = 26;

    private const int NoSuchFile = 2;

    private static async Task<(BuildProcessResult Result, int Starts)> RunAsync(int failures, int errno)
    {
        int starts = 0;
        BuildProcessResult result = await BuildProcess.RunUnsandboxedAsync(
            "/bin/true",
            ["build"],
            Path.GetTempPath(),
            environment: null,
            process =>
            {
                starts++;
                return starts <= failures ? throw new Win32Exception(errno) : process.Start();
            },
            TimeProvider.System,
            TestContext.Current.CancellationToken);
        return (result, starts);
    }

    [Fact]
    public async Task TwoBusyStarts_AreRetriedAndTheThirdSucceedsAsync()
    {
        (BuildProcessResult result, int starts) = await RunAsync(failures: 2, TextFileBusy);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(3, starts);
    }

    [Fact]
    public async Task MoreBusyStartsThanTheBound_AreTheCouldNotStartResultAsync()
    {
        (BuildProcessResult result, int starts) = await RunAsync(failures: 100, TextFileBusy);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("could not start", result.Output, StringComparison.Ordinal);
        Assert.Equal(5, starts);
    }

    [Fact]
    public async Task AnotherErrno_IsNotRetriedAsync()
    {
        (BuildProcessResult result, int starts) = await RunAsync(failures: 1, NoSuchFile);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(1, starts);
    }
}
